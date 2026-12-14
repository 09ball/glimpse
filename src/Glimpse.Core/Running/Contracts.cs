namespace Glimpse.Core.Running;

/// <summary>One captured frame. The runner never inspects it; its layout is agreed by the capture source and the finder.</summary>
public sealed record Frame(int Width, int Height, ReadOnlyMemory<byte> Pixels);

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

/// <summary>Performs one input action. Does not retry internally and honors cancellation.</summary>
public interface IInputController
{
    ValueTask ClickAsync(MatchPoint point, CancellationToken cancellationToken);
}
