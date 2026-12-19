using Glimpse.Core.Running;

namespace Glimpse.Tests.Running;

internal sealed class FakeCapture(ManualTimeProvider time) : ICaptureSource
{
    public List<TimeSpan> Times { get; } = [];

    public Func<int, CancellationToken, ValueTask>? Hook { get; set; }

    public int Count => Times.Count;

    public async ValueTask<Frame> CaptureAsync(CancellationToken cancellationToken)
    {
        Times.Add(time.Elapsed);
        if (Hook is not null)
        {
            await Hook(Count, cancellationToken);
        }

        return Frame.CreatePacked(1, 1, FramePixelFormat.Bgr24, new byte[3]);
    }
}

internal sealed class FakeFinder : IFinder
{
    public List<ImageTarget> Targets { get; } = [];

    public Func<int, FindResult> Script { get; set; } = _ => FindResult.NoMatch;

    public int Count => Targets.Count;

    public ValueTask<FindResult> FindAsync(Frame frame, ImageTarget target, CancellationToken cancellationToken)
    {
        Targets.Add(target);
        return ValueTask.FromResult(Script(Count));
    }
}

internal sealed class FakeInput(ManualTimeProvider time) : IInputController
{
    public List<MatchPoint> Clicks { get; } = [];

    public List<TimeSpan> Times { get; } = [];

    public Action<int>? Hook { get; set; }

    public ValueTask ClickAsync(MatchPoint point, CancellationToken cancellationToken)
    {
        Clicks.Add(point);
        Times.Add(time.Elapsed);
        Hook?.Invoke(Clicks.Count);
        return ValueTask.CompletedTask;
    }
}
