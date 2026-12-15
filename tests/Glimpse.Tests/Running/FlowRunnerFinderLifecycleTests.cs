using Glimpse.Core.Flows;
using Glimpse.Core.Running;
using Glimpse.Tests.Flows;

namespace Glimpse.Tests.Running;

/// <summary>The per-run finder lifecycle: lazy creation, reuse within one run, disposal on every exit path.</summary>
public sealed class FlowRunnerFinderLifecycleTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly ManualTimeProvider _time = new();
    private readonly FakeCapture _capture;
    private readonly FakeInput _input;
    private readonly CountingFactory _factory = new();
    private readonly FlowRunner _runner;

    public FlowRunnerFinderLifecycleTests()
    {
        _capture = new FakeCapture(_time);
        _input = new FakeInput(_time);
        _runner = new FlowRunner(_capture, _factory, _input, _time);
        _dir.WriteFile("a.png");
        _dir.WriteFile("b.png");
    }

    public void Dispose() => _dir.Dispose();

    private static ImageStep Image(string image = "a.png", int searchTimeoutMs = 10_000, bool optional = false) =>
        new(image, 0.8, searchTimeoutMs, optional, 1, 30_000);

    private Task<FlowRunResult> Run(CancellationToken ct, params FlowStep[] steps) =>
        _time.DriveAsync(_runner.RunAsync(new Flow(1, steps), _dir.Path, ct));

    [Fact]
    public async Task No_finder_is_created_for_a_flow_without_image_steps()
    {
        FlowRunResult result = await Run(CancellationToken.None, new WaitStep(10, 1000));
        Assert.Equal(FlowRunStatus.Completed, result.Status);
        Assert.Equal(0, _factory.Created);
    }

    [Fact]
    public async Task No_finder_is_created_when_the_asset_is_invalid()
    {
        FlowRunResult result = await Run(CancellationToken.None, Image("missing.png"));
        Assert.Equal(StepFailureKind.AssetInvalid, result.Failure!.Kind);
        Assert.Equal(0, _factory.Created);
    }

    [Fact]
    public async Task One_finder_serves_every_image_step_and_retry_of_a_run_then_is_disposed()
    {
        int attempts = 0;
        _factory.Script = _ => ++attempts >= 3 ? FindResult.Match(new MatchPoint(1, 2)) : FindResult.NoMatch;

        FlowRunResult result = await Run(CancellationToken.None, Image("a.png"), Image("b.png"));

        Assert.Equal(FlowRunStatus.Completed, result.Status);
        Assert.Equal(1, _factory.Created);
        Assert.Equal(4, _factory.Finders[0].Calls);
        Assert.Equal(1, _factory.Finders[0].Disposals);
    }

    [Fact]
    public async Task Each_run_gets_its_own_finder()
    {
        _factory.Script = _ => FindResult.Match(new MatchPoint(1, 1));
        await Run(CancellationToken.None, Image());
        await Run(CancellationToken.None, Image());

        Assert.Equal(2, _factory.Created);
        Assert.NotSame(_factory.Finders[0], _factory.Finders[1]);
        Assert.All(_factory.Finders, f => Assert.Equal(1, f.Disposals));
    }

    [Fact]
    public async Task Finder_is_disposed_when_a_step_fails()
    {
        _factory.Script = _ => throw new InvalidOperationException("boom");
        FlowRunResult result = await Run(CancellationToken.None, Image());

        Assert.Equal(StepFailureKind.FinderFailed, result.Failure!.Kind);
        Assert.Equal(1, _factory.Finders[0].Disposals);
    }

    [Fact]
    public async Task Finder_is_disposed_when_the_run_is_cancelled()
    {
        using var cts = new CancellationTokenSource();
        _factory.Script = _ =>
        {
            cts.Cancel();
            return FindResult.NoMatch;
        };

        FlowRunResult result = await Run(cts.Token, Image());

        Assert.Equal(FlowRunStatus.Cancelled, result.Status);
        Assert.Equal(1, _factory.Finders[0].Disposals);
    }

    [Fact]
    public async Task Finder_is_disposed_when_an_optional_step_is_skipped()
    {
        FlowRunResult result = await Run(CancellationToken.None, Image(searchTimeoutMs: 200, optional: true));
        Assert.Equal(StepOutcome.Skipped, result.Steps[0].Outcome);
        Assert.Equal(1, _factory.Finders[0].Disposals);
    }

    [Fact]
    public async Task Factory_failure_is_a_finder_failure_and_nothing_leaks()
    {
        _factory.CreateException = new InvalidOperationException("no native library");
        FlowRunResult result = await Run(CancellationToken.None, Image());

        Assert.Equal(StepFailureKind.FinderFailed, result.Failure!.Kind);
        Assert.Same(_factory.CreateException, result.Failure.Exception);
        Assert.Equal(0, _factory.Created);
    }

    [Fact]
    public async Task A_finder_passed_directly_is_never_disposed_by_the_runner()
    {
        var finder = new CountingFinder { Script = _ => FindResult.Match(new MatchPoint(1, 1)) };
        var runner = new FlowRunner(_capture, finder, _input, _time);
        await _time.DriveAsync(runner.RunAsync(new Flow(1, [Image()]), _dir.Path, CancellationToken.None));
        Assert.Equal(0, finder.Disposals);
    }

    private sealed class CountingFinder : IFinder, IDisposable
    {
        public Func<int, FindResult> Script { get; set; } = _ => FindResult.NoMatch;

        public int Calls { get; private set; }

        public int Disposals { get; private set; }

        public ValueTask<FindResult> FindAsync(Frame frame, ImageTarget target, CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(Script(Calls));
        }

        public void Dispose() => Disposals++;
    }

    private sealed class CountingFactory : IFinderFactory
    {
        public List<CountingFinder> Finders { get; } = [];

        public Func<int, FindResult>? Script { get; set; }

        public Exception? CreateException { get; set; }

        public int Created => Finders.Count;

        public IFinder Create()
        {
            if (CreateException is not null)
            {
                throw CreateException;
            }

            var finder = new CountingFinder();
            if (Script is { } script)
            {
                finder.Script = calls => script(calls);
            }

            Finders.Add(finder);
            return finder;
        }
    }
}
