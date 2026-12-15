using OpenCvSharp;

namespace Glimpse.Adapters.Imaging;

/// <summary>Decodes a preflighted PNG snapshot into an opaque, 8-bit, BGR or gray <see cref="Mat"/>.</summary>
internal static class TemplateDecoder
{
    /// <summary>Channels of the canonical cached representation.</summary>
    public static int Channels(bool grayscale) => grayscale ? 1 : 3;

    /// <exception cref="TemplateException">The decoder failed, the image is not opaque or the size disagrees with IHDR.</exception>
    public static Mat Decode(byte[] snapshot, PngInfo info, bool grayscale)
    {
        // The EXIF orientation flag must not rotate the image away from the size the header declared.
        ImreadModes flags = info.HasAlphaChannel
            ? ImreadModes.Unchanged
            : (grayscale ? ImreadModes.Grayscale : ImreadModes.Color) | ImreadModes.IgnoreOrientation;

        Mat decoded;
        try
        {
            decoded = Cv2.ImDecode(snapshot, flags);
        }
        catch (OpenCVException e)
        {
            throw new TemplateException($"PNG could not be decoded: {e.Message}", e);
        }

        Mat? result = null;
        bool success = false;
        try
        {
            if (decoded.Empty())
            {
                throw new TemplateException("PNG could not be decoded");
            }

            if (decoded.Width != info.Width || decoded.Height != info.Height)
            {
                throw new TemplateException("decoded PNG size does not match its header");
            }

            result = info.HasAlphaChannel ? DropOpaqueAlpha(decoded, grayscale) : EnsureEightBit(decoded, grayscale);
            success = true;
            return result;
        }
        finally
        {
            if (!ReferenceEquals(result, decoded))
            {
                decoded.Dispose();
            }

            if (!success)
            {
                result?.Dispose();
            }
        }
    }

    private static Mat EnsureEightBit(Mat decoded, bool grayscale)
    {
        if (decoded.Depth() != MatType.CV_8U || decoded.Channels() != Channels(grayscale))
        {
            throw new TemplateException("PNG decoded to an unexpected pixel format");
        }

        return decoded;
    }

    private static Mat DropOpaqueAlpha(Mat decoded, bool grayscale)
    {
        int channels = decoded.Channels();
        MatType depth = decoded.Depth();
        if ((channels != 2 && channels != 4) || (depth != MatType.CV_8U && depth != MatType.CV_16U))
        {
            throw new TemplateException("PNG with alpha decoded to an unexpected pixel format");
        }

        double opaque = depth == MatType.CV_8U ? 255 : 65535;
        using (var alpha = new Mat())
        {
            Cv2.ExtractChannel(decoded, alpha, channels - 1);
            Cv2.MinMaxLoc(alpha, out double min, out _);
            if (min != opaque)
            {
                throw new TemplateException("PNG has non-opaque alpha; templates must be fully opaque");
            }
        }

        using Mat eight = depth == MatType.CV_8U ? decoded.Clone() : ToEightBit(decoded);
        var color = new Mat();
        try
        {
            if (channels == 2)
            {
                Cv2.ExtractChannel(eight, color, 0);
                if (grayscale)
                {
                    return color;
                }

                var bgr = new Mat();
                try
                {
                    Cv2.CvtColor(color, bgr, ColorConversionCodes.GRAY2BGR);
                }
                catch
                {
                    bgr.Dispose();
                    throw;
                }

                color.Dispose();
                return bgr;
            }

            Cv2.CvtColor(eight, color, grayscale ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGRA2BGR);
            return color;
        }
        catch
        {
            color.Dispose();
            throw;
        }
    }

    private static Mat ToEightBit(Mat sixteen)
    {
        var eight = new Mat();
        try
        {
            sixteen.ConvertTo(eight, MatType.CV_8U, 1.0 / 257.0);
            return eight;
        }
        catch
        {
            eight.Dispose();
            throw;
        }
    }
}
