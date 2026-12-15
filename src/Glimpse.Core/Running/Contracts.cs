namespace Glimpse.Core.Running;

/// <summary>Pixel layout and channel order of a <see cref="Frame"/>. Channels are 8 bits each.</summary>
public enum FramePixelFormat
{
    /// <summary>One byte per pixel, grayscale.</summary>
    Gray8 = 1,

    /// <summary>Three bytes per pixel: red, green, blue.</summary>
    Rgb24 = 2,

    /// <summary>Three bytes per pixel: blue, green, red.</summary>
    Bgr24 = 3,

    /// <summary>Four bytes per pixel: red, green, blue, alpha.</summary>
    Rgba32 = 4,

    /// <summary>Four bytes per pixel: blue, green, red, alpha.</summary>
    Bgra32 = 5,
}

/// <summary>
/// One captured frame. Rows are <see cref="StrideBytes"/> apart, so a row may be followed by padding. The
/// constructor validates the layout (see <see cref="Validate"/>) and throws <see cref="ArgumentException"/>
/// or <see cref="ArgumentOutOfRangeException"/> when it is inconsistent.
/// </summary>
/// <remarks>
/// A frame does not copy its pixels. The backing memory must stay alive and unchanged until the
/// <see cref="IFinder.FindAsync"/> call that uses the frame has completed.
/// </remarks>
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

    /// <summary>Bytes between the starts of two consecutive rows.</summary>
    public int StrideBytes { get; }

    public ReadOnlyMemory<byte> Pixels { get; }

    /// <summary>Creates a tightly packed frame (no row padding).</summary>
    public static Frame CreatePacked(int width, int height, FramePixelFormat format, ReadOnlyMemory<byte> pixels)
    {
        int bytesPerPixel = BytesPerPixel(format);
        if (width <= 0 || (long)width * bytesPerPixel > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "width is not positive or its row is too large");
        }

        return new Frame(width, height, format, width * bytesPerPixel, pixels);
    }

    /// <summary>Bytes per pixel of a valid format. Throws for an undefined value.</summary>
    public static int BytesPerPixel(FramePixelFormat format) => format switch
    {
        FramePixelFormat.Gray8 => 1,
        FramePixelFormat.Rgb24 or FramePixelFormat.Bgr24 => 3,
        FramePixelFormat.Rgba32 or FramePixelFormat.Bgra32 => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "undefined pixel format"),
    };

    /// <summary>The bytes of payload a layout needs: <c>stride * (height - 1) + rowBytes</c>. Overflow-safe.</summary>
    public static long RequiredPayloadBytes(int width, int height, FramePixelFormat format, int strideBytes)
    {
        long rowBytes = checked((long)width * BytesPerPixel(format));
        return checked((long)strideBytes * (height - 1) + rowBytes);
    }

    /// <summary>Checks a layout without allocating. Returns an error message, or null when it is consistent.</summary>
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

/// <summary>A point in the coordinate space of the captured frames.</summary>
public readonly record struct MatchPoint(int X, int Y);

/// <summary>What a finder looks for: a resolved image file and the minimum match score.</summary>
public sealed record ImageTarget(string ImagePath, double Threshold);

/// <summary>The result of checking one target against one frame. <see cref="Point"/> is null for no match.</summary>
public sealed record FindResult(MatchPoint? Point)
{
    public static FindResult NoMatch { get; } = new((MatchPoint?)null);

    public static FindResult Match(MatchPoint point) => new(point);
}

/// <summary>Captures one frame per request. Does not retry internally and honors cancellation.</summary>
public interface ICaptureSource
{
    ValueTask<Frame> CaptureAsync(CancellationToken cancellationToken);
}

/// <summary>Checks one target against one frame. Does not retry internally and honors cancellation.</summary>
public interface IFinder
{
    ValueTask<FindResult> FindAsync(Frame frame, ImageTarget target, CancellationToken cancellationToken);
}

/// <summary>
/// Creates the <see cref="IFinder"/> a run uses. The runner creates one finder lazily, at the first image
/// step, reuses it only for that run and disposes it (if it is <see cref="IDisposable"/>) on every exit path.
/// Construction must be lightweight.
/// </summary>
public interface IFinderFactory
{
    IFinder Create();
}

/// <summary>Performs one input action. Does not retry internally and honors cancellation.</summary>
public interface IInputController
{
    ValueTask ClickAsync(MatchPoint point, CancellationToken cancellationToken);
}
