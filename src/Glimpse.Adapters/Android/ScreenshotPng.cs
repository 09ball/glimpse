using System.Buffers.Binary;
using Glimpse.Adapters.Imaging;

namespace Glimpse.Adapters.Android;

/// <summary>
/// Bounded PNG preflight for a device screenshot: signature, IHDR (with CRC), dimensions and limits, and chunk
/// boundaries up to a clean IEND. Not a decoder; the pixel stream is validated by the OpenCV decoder afterwards.
/// </summary>
internal static class ScreenshotPng
{
    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private const uint IhdrType = 0x49484452;
    private const uint IdatType = 0x49444154;
    private const uint IendType = 0x49454E44;
    private const uint ActlType = 0x6163544C;

    /// <summary>Validates <paramref name="png"/> and returns its declared size.</summary>
    /// <exception cref="AdbDeviceException">The data is not an acceptable screenshot.</exception>
    public static (int Width, int Height) Inspect(ReadOnlySpan<byte> png)
    {
        if (png.Length > ScreenshotLimits.MaxEncodedBytes)
        {
            throw Invalid($"screenshot is larger than {ScreenshotLimits.MaxEncodedBytes} bytes");
        }

        if (png.Length < Signature.Length || !png[..Signature.Length].SequenceEqual(Signature))
        {
            throw Invalid("screenshot is not a PNG (bad signature)");
        }

        const int ihdrChunkSize = 4 + 4 + 13 + 4;
        if (png.Length < Signature.Length + ihdrChunkSize)
        {
            throw Invalid("screenshot is truncated before the end of the IHDR chunk");
        }

        ReadOnlySpan<byte> first = png.Slice(Signature.Length, ihdrChunkSize);
        if (BinaryPrimitives.ReadUInt32BigEndian(first) != 13 || BinaryPrimitives.ReadUInt32BigEndian(first[4..]) != IhdrType)
        {
            throw Invalid("screenshot first chunk is not a 13-byte IHDR");
        }

        if (Crc32.Compute(first.Slice(4, 4 + 13)) != BinaryPrimitives.ReadUInt32BigEndian(first[21..]))
        {
            throw Invalid("screenshot IHDR chunk has a bad CRC");
        }

        uint width = BinaryPrimitives.ReadUInt32BigEndian(first[8..]);
        uint height = BinaryPrimitives.ReadUInt32BigEndian(first[12..]);
        byte bitDepth = first[16];
        byte colorType = first[17];
        if (width == 0 || height == 0)
        {
            throw Invalid("screenshot has a zero width or height");
        }

        if (width > ScreenshotLimits.MaxDimension || height > ScreenshotLimits.MaxDimension)
        {
            throw Invalid($"screenshot is {width}x{height}; the limit is {ScreenshotLimits.MaxDimension} per side");
        }

        if ((long)width * height > ScreenshotLimits.MaxPixels)
        {
            throw Invalid($"screenshot is {width}x{height}; the limit is {ScreenshotLimits.MaxPixels} pixels");
        }

        if (!IsValidDepth(colorType, bitDepth) || first[18] != 0 || first[19] != 0 || first[20] > 1)
        {
            throw Invalid("screenshot IHDR has an invalid colour type, bit depth or method");
        }

        WalkChunks(png, Signature.Length + ihdrChunkSize);
        return ((int)width, (int)height);
    }

    private static bool IsValidDepth(byte colorType, byte bitDepth) => colorType switch
    {
        0 => bitDepth is 1 or 2 or 4 or 8 or 16,
        2 or 4 or 6 => bitDepth is 8 or 16,
        3 => bitDepth is 1 or 2 or 4 or 8,
        _ => false,
    };

    private static void WalkChunks(ReadOnlySpan<byte> png, int position)
    {
        bool sawData = false;
        while (true)
        {
            if (png.Length - position < 12)
            {
                throw Invalid("screenshot is truncated: a chunk header is incomplete or IEND is missing");
            }

            uint length = BinaryPrimitives.ReadUInt32BigEndian(png[position..]);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(png[(position + 4)..]);
            if (length > int.MaxValue || (long)length + 12 > png.Length - position)
            {
                throw Invalid("screenshot is truncated or has a chunk that runs past the end of the data");
            }

            if (type == ActlType)
            {
                throw Invalid("animated PNG screenshots are not supported");
            }

            if (type == IhdrType)
            {
                throw Invalid("screenshot has more than one IHDR chunk");
            }

            sawData |= type == IdatType;
            position += 12 + (int)length;
            if (type == IendType)
            {
                if (length != 0 || !sawData || position != png.Length)
                {
                    throw Invalid("screenshot has no image data, a non-empty IEND or trailing data");
                }

                return;
            }
        }
    }

    private static AdbDeviceException Invalid(string message) => new(AdbDeviceFailure.InvalidScreenshot, message);
}
