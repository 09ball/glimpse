using Glimpse.Core.Running;
using OpenCvSharp;

namespace Glimpse.Adapters.Android;

internal static class ScreenshotDecoder
{
    public const long MaxFrameBytes = ScreenshotLimits.MaxPixels * 3;

    public static Frame Decode(byte[] snapshot, int width, int height)
    {
        // Bounds first, so the arithmetic below cannot overflow: at most 8192 * 3 * 8192 bytes before the pixel cap.
        if (width <= 0 || height <= 0 || width > ScreenshotLimits.MaxDimension || height > ScreenshotLimits.MaxDimension
            || (long)width * height > ScreenshotLimits.MaxPixels)
        {
            throw new AdbDeviceException(AdbDeviceFailure.InvalidScreenshot, "screenshot frame size is out of bounds");
        }

        long rowBytes = checked((long)width * 3);
        long frameBytes = checked(rowBytes * height);

        Mat decoded;
        try
        {
            // Colour mode: 8-bit, three channels, BGR order; alpha is dropped. Orientation must not change the size.
            decoded = Cv2.ImDecode(snapshot, ImreadModes.Color | ImreadModes.IgnoreOrientation);
        }
        catch (OpenCVException e)
        {
            throw new AdbDeviceException(AdbDeviceFailure.InvalidScreenshot, $"screenshot could not be decoded: {e.Message}", e);
        }

        using (decoded)
        {
            if (decoded.Empty())
            {
                throw new AdbDeviceException(AdbDeviceFailure.InvalidScreenshot, "screenshot could not be decoded");
            }

            if (decoded.Width != width || decoded.Height != height)
            {
                throw new AdbDeviceException(AdbDeviceFailure.InvalidScreenshot, "decoded screenshot size does not match its header");
            }

            if (decoded.Depth() != MatType.CV_8U || decoded.Channels() != 3)
            {
                throw new AdbDeviceException(AdbDeviceFailure.InvalidScreenshot, "screenshot decoded to an unexpected pixel format");
            }

            long step = (long)decoded.Step();
            if (step < rowBytes || step * height > int.MaxValue)
            {
                throw new AdbDeviceException(AdbDeviceFailure.InvalidScreenshot, "decoded screenshot has an invalid row stride");
            }

            // Copy row by row using the native stride into a packed managed buffer (stride = width * 3).
            byte[] pixels = new byte[(int)frameBytes];
            IntPtr origin = decoded.Data;
            for (int y = 0; y < height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(origin, checked((int)(step * y))), pixels, (int)(rowBytes * y), (int)rowBytes);
            }

            return Frame.CreatePacked(width, height, FramePixelFormat.Bgr24, pixels);
        }
    }
}
