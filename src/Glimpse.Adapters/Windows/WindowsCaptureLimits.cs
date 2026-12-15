namespace Glimpse.Adapters.Windows;

internal static class WindowsCaptureLimits
{
    internal const int MaxDimension = 8192;
    internal const long MaxPixels = 16_000_000;
    internal const int SourceBytesPerPixel = 4;
    internal const int OutputBytesPerPixel = 3;

    internal readonly record struct Layout(int Width, int Height, int SourceStride, int OutputStride, int SourceBytes, int OutputBytes);

    internal static Layout Validate(long width, long height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new WindowsDesktopException(WindowsDesktopFailure.InvalidMonitorBounds, $"monitor size {width}x{height} is not positive");
        }

        if (width > MaxDimension || height > MaxDimension)
        {
            throw TooLarge($"monitor size {width}x{height} exceeds {MaxDimension} pixels on a side");
        }

        try
        {
            long pixels = checked(width * height);
            if (pixels > MaxPixels)
            {
                throw TooLarge($"monitor size {width}x{height} exceeds {MaxPixels} pixels");
            }

            long sourceStride = checked(width * SourceBytesPerPixel);
            long outputStride = checked(width * OutputBytesPerPixel);
            long sourceBytes = checked(sourceStride * height);
            long outputBytes = checked(outputStride * height);
            if (sourceBytes > int.MaxValue || outputBytes > int.MaxValue)
            {
                throw TooLarge($"monitor size {width}x{height} needs more than {int.MaxValue} bytes");
            }

            return new Layout((int)width, (int)height, (int)sourceStride, (int)outputStride, (int)sourceBytes, (int)outputBytes);
        }
        catch (OverflowException e)
        {
            throw new WindowsDesktopException(WindowsDesktopFailure.CaptureTooLarge, $"monitor size {width}x{height} overflows", e);
        }
    }

    private static WindowsDesktopException TooLarge(string message) => new(WindowsDesktopFailure.CaptureTooLarge, message);
}
