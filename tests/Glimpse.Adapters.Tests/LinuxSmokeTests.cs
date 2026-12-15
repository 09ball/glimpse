using Glimpse.Adapters.Imaging;
using Glimpse.Core.Flows;
using Glimpse.Core.Running;
using Glimpse.Synthetic;

namespace Glimpse.Adapters.Tests;

/// <summary>Loads the real OpenCV native library, decodes a generated PNG and runs a real match, through the public API.</summary>
public sealed class SmokeTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Native_opencv_decodes_a_generated_png_and_matches()
    {
        string path = _dir.Write("target.png", Scenes.TemplatePng());
        using var finder = (OpenCvImageFinder)new OpenCvImageFinderFactory().Create();
        FindResult hit = await finder.FindAsync(
            Scenes.Bgr(Scenes.Scene((Scenes.Template(), 64, 48))), new ImageTarget(path, 0.9), CancellationToken.None);
        Assert.Equal(new MatchPoint(84, 63), hit.Point);

        FindResult miss = await finder.FindAsync(Scenes.Bgr(Scenes.Scene()), new ImageTarget(path, 0.9), CancellationToken.None);
        Assert.Null(miss.Point);
    }

    [Fact]
    public async Task Runner_with_the_real_finder_clicks_the_matched_point_and_disposes_the_finder()
    {
        _dir.Write("target.png", Scenes.TemplatePng());
        var frame = Scenes.Bgr(Scenes.Scene((Scenes.Template(), 64, 48)));
        var input = new RecordingInput();
        var factory = new TrackingFactory(new OpenCvImageFinderFactory());
        var runner = new FlowRunner(new FixedCapture(frame), factory, input);
        var flow = new Flow(1, [new ImageStep("target.png", 0.9, 1000, false, 1, 5000)]);

        FlowRunResult result = await runner.RunAsync(flow, _dir.Path, CancellationToken.None);

        Assert.Equal(FlowRunStatus.Completed, result.Status);
        Assert.Equal([new MatchPoint(84, 63)], input.Clicks);
        Assert.Equal(1, factory.Created);
        Assert.True(factory.AllDisposed);
    }

    [Fact]
    public async Task Runner_maps_a_cache_cap_failure_to_a_finder_failure()
    {
        _dir.Write("target.png", Scenes.TemplatePng());
        var frame = Scenes.Bgr(Scenes.Scene((Scenes.Template(), 64, 48)));
        var runner = new FlowRunner(
            new FixedCapture(frame),
            new OpenCvImageFinderFactory(new ImageMatchingOptions { CacheLimitBytes = 100 }),
            new RecordingInput());
        var flow = new Flow(1, [new ImageStep("target.png", 0.9, 1000, Optional: true, 1, 5000)]);

        FlowRunResult result = await runner.RunAsync(flow, _dir.Path, CancellationToken.None);

        Assert.Equal(FlowRunStatus.Failed, result.Status); // not skipped, even though the step is optional
        Assert.Equal(StepFailureKind.FinderFailed, result.Failure!.Kind);
        Assert.IsType<TemplateCacheLimitException>(result.Failure.Exception);
    }

    private sealed class FixedCapture(Frame frame) : ICaptureSource
    {
        public ValueTask<Frame> CaptureAsync(CancellationToken cancellationToken) => ValueTask.FromResult(frame);
    }

    private sealed class RecordingInput : IInputController
    {
        public List<MatchPoint> Clicks { get; } = [];

        public ValueTask ClickAsync(MatchPoint point, CancellationToken cancellationToken)
        {
            Clicks.Add(point);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TrackingFactory(IFinderFactory inner) : IFinderFactory
    {
        private readonly List<OpenCvImageFinder> _created = [];

        public int Created => _created.Count;

        public bool AllDisposed => _created.All(f => f.IsDisposed);

        public IFinder Create()
        {
            var finder = (OpenCvImageFinder)inner.Create();
            _created.Add(finder);
            return finder;
        }
    }
}
