namespace Glimpse.Core.Running;

public enum FramePixelFormat
{
    Gray8 = 1,

    Rgb24 = 2,

    Bgr24 = 3,

    Rgba32 = 4,

    Bgra32 = 5,
}

// A frame does not copy its pixels: the memory must stay alive and unchanged until the FindAsync call using it completes.
public sealed record Frame
{
    public Frame(int width, int height, FramePixelFormat format, int strideBytes, ReadOnlyMemory<byte> pixels)
    {
        string? error = Validate(width, height, format, strideBytes, pixels.Length);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(pixels));
        }

        Width = width;
        Height = height;
        Format = format;
        StrideBytes = strideBytes;
        Pixels = pixels;
    }

    public int Width { get; }

    public int Height { get; }

    public FramePixelFormat Format { get; }

    public int StrideBytes { get; }

    public ReadOnlyMemory<byte> Pixels { get; }

    public static Frame CreatePacked(int width, int height, FramePixelFormat format, ReadOnlyMemory<byte> pixels)
    {
        int bytesPerPixel = BytesPerPixel(format);
        if (width <= 0 || (long)width * bytesPerPixel > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "width is not positive or its row is too large");
        }

        return new Frame(width, height, format, width * bytesPerPixel, pixels);
    }

    public static int BytesPerPixel(FramePixelFormat format) => format switch
    {
        FramePixelFormat.Gray8 => 1,
        FramePixelFormat.Rgb24 or FramePixelFormat.Bgr24 => 3,
        FramePixelFormat.Rgba32 or FramePixelFormat.Bgra32 => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "undefined pixel format"),
    };

    public static long RequiredPayloadBytes(int width, int height, FramePixelFormat format, int strideBytes)
    {
        long rowBytes = checked((long)width * BytesPerPixel(format));
        return checked((long)strideBytes * (height - 1) + rowBytes);
    }

    public static string? Validate(int width, int height, FramePixelFormat format, int strideBytes, long payloadLength)
    {
        if (width <= 0 || height <= 0)
        {
            return $"frame dimensions must be positive (got {width}x{height})";
        }

        if (!Enum.IsDefined(format))
        {
            return $"undefined pixel format {(int)format}";
        }

        long rowBytes = (long)width * BytesPerPixel(format);
        if (strideBytes < rowBytes)
        {
            return $"stride {strideBytes} is smaller than the row size {rowBytes}";
        }

        long required = (long)strideBytes * (height - 1) + rowBytes;
        if (payloadLength < required)
        {
            return $"payload has {payloadLength} bytes but the layout needs {required}";
        }

        return null;
    }
}

public readonly record struct MatchPoint(int X, int Y);

public sealed record ImageTarget(string ImagePath, double Threshold);

public sealed record FindResult(MatchPoint? Point)
{
    public static FindResult NoMatch { get; } = new((MatchPoint?)null);

    public static FindResult Match(MatchPoint point) => new(point);
}

public interface ICaptureSource
{
    ValueTask<Frame> CaptureAsync(CancellationToken cancellationToken);
}

public interface IFinder
{
    ValueTask<FindResult> FindAsync(Frame frame, ImageTarget target, CancellationToken cancellationToken);
}

// One finder per run, created lazily at the first image step and disposed on every exit path.
public interface IFinderFactory
{
    IFinder Create();
}

public interface IInputController
{
    ValueTask ClickAsync(MatchPoint point, CancellationToken cancellationToken);
}
