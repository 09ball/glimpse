using Glimpse.Core.Flows;
using Glimpse.Core.Running;
using Glimpse.Tests.Flows;

namespace Glimpse.Tests.Running;

public sealed class FlowRunnerTests : IDisposable
{
    private static readonly MatchPoint Point = new(12, 34);

    private readonly TempDirectory _dir = new();
    private readonly ManualTimeProvider _time = new();
    private readonly FakeCapture _capture;
    private readonly FakeFinder _finder = new();
    private readonly FakeInput _input;
    private readonly FlowRunner _runner;

    public FlowRunnerTests()
    {
        _capture = new FakeCapture(_time);
        _input = new FakeInput(_time);
        _runner = new FlowRunner(_capture, _finder, _input, _time);
        _dir.WriteFile("a.png");
        _dir.WriteFile("b.png");
    }

    public void Dispose() => _dir.Dispose();

    private static ImageStep Image(
        string image = "a.png",
        double threshold = 0.8,
        int searchTimeoutMs = 10_000,
        bool optional = false,
        int clickCount = 1,
        int stepTimeoutMs = 30_000) =>
        new(image, threshold, searchTimeoutMs, optional, clickCount, stepTimeoutMs);

    private static WaitStep Wait(int durationMs = 1_000, int stepTimeoutMs = 30_000) => new(durationMs, stepTimeoutMs);

    private Task<FlowRunResult> Start(CancellationToken ct, params FlowStep[] steps) =>
        _runner.RunAsync(new Flow(1, steps), _dir.Path, ct);

    private Task<FlowRunResult> Run(params FlowStep[] steps) => _time.DriveAsync(Start(CancellationToken.None, steps));

    private static void AssertFailed(FlowRunResult result, StepFailureKind kind, int index)
    {
        Assert.Equal(FlowRunStatus.Failed, result.Status);
        Assert.Equal(kind, result.Failure!.Kind);
        Assert.Equal(index, result.Steps[^1].Index);
    }

    private static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);

    // --- normal execution ---

    [Fact]
    public async Task Empty_flow_completes()
    {
        FlowRunResult result = await Run();

        Assert.Equal(FlowRunStatus.Completed, result.Status);
        Assert.Empty(result.Steps);
        Assert.Null(result.Failure);
    }

    [Fact]
    public async Task Image_step_found_on_first_attempt_clicks_once_without_delay()
    {
        _finder.Script = _ => FindResult.Match(Point);

        FlowRunResult result = await Run(Image(threshold: 0.9));

        Assert.Equal(FlowRunStatus.Completed, result.Status);
        Assert.Equal(StepOutcome.Completed, Assert.Single(result.Steps).Outcome);
        Assert.Equal(1, _capture.Count);
        Assert.Equal(1, _finder.Count);
        Assert.Equal([Point], _input.Clicks);
        Assert.Equal(TimeSpan.Zero, _time.Elapsed);
    }

    [Fact]
    public async Task Finder_receives_resolved_image_path_and_threshold()
    {
        _finder.Script = _ => FindResult.Match(Point);

        await Run(Image(image: "b.png", threshold: 0.95));

        ImageTarget target = Assert.Single(_finder.Targets);
        Assert.Equal(_dir.Combine("b.png"), target.ImagePath);
        Assert.Equal(0.95, target.Threshold);
    }

    [Fact]
    public async Task Steps_run_in_order_and_wait_uses_no_capture_or_input()
    {
        _finder.Script = _ => FindResult.Match(Point);

        FlowRunResult result = await Run(Wait(500), Image(), Wait(200));

        Assert.Equal(FlowRunStatus.Completed, result.Status);
        Assert.Equal([0, 1, 2], result.Steps.Select(s => s.Index));
        Assert.All(result.Steps, s => Assert.Equal(StepOutcome.Completed, s.Outcome));
        Assert.Equal([Ms(500)], _capture.Times);
        Assert.Equal([Ms(500)], _input.Times);
        Assert.Equal(Ms(700), _time.Elapsed);
    }

    [Fact]
    public async Task Wait_step_completes_only_after_its_duration()
    {
        Task<FlowRunResult> run = Start(CancellationToken.None, Wait(1_000));

        await _time.WaitForDelayAsync();
        _time.Advance(Ms(999));
        Assert.False(run.IsCompleted);
        _time.Advance(Ms(1));

        Assert.Equal(FlowRunStatus.Completed, (await run).Status);
        Assert.Equal(0, _capture.Count);
        Assert.Empty(_input.Clicks);
    }

    // --- retry cadence ---

    [Fact]
    public async Task No_match_retries_at_a_fixed_150_ms_cadence()
    {
        _finder.Script = n => n < 4 ? FindResult.NoMatch : FindResult.Match(Point);

        FlowRunResult result = await Run(Image());

        Assert.Equal(FlowRunStatus.Completed, result.Status);
        Assert.Equal([Ms(0), Ms(150), Ms(300), Ms(450)], _capture.Times);
        Assert.Equal(4, _finder.Count);
        Assert.Equal([Ms(450)], _input.Times);
    }

    [Fact]
    public async Task Each_search_attempt_is_one_capture_and_one_find()
    {
        _finder.Script = n => n < 3 ? FindResult.NoMatch : FindResult.Match(Point);

        await Run(Image());

        Assert.Equal(_capture.Count, _finder.Count);
    }

    // --- deadlines ---

    [Fact]
    public async Task Search_deadline_fails_a_required_step_after_the_attempts_that_fit()
    {
        FlowRunResult result = await Run(Image(searchTimeoutMs: 1_000), Wait());

        AssertFailed(result, StepFailureKind.SearchTimedOut, 0);
        Assert.Single(result.Steps);
        Assert.Equal(
            [Ms(0), Ms(150), Ms(300), Ms(450), Ms(600), Ms(750), Ms(900)],
            _capture.Times);
        Assert.Empty(_input.Clicks);
        Assert.Equal(Ms(1_000), _time.Elapsed);
    }

    [Fact]
    public async Task Step_deadline_fails_the_step_before_the_search_deadline()
    {
        FlowRunResult result = await Run(Image(searchTimeoutMs: 10_000, stepTimeoutMs: 500));

        AssertFailed(result, StepFailureKind.StepTimedOut, 0);
        Assert.Equal(Ms(500), _time.Elapsed);
        Assert.Empty(_input.Clicks);
    }

    [Fact]
    public async Task Step_deadline_wins_a_tie_with_the_search_deadline()
    {
        FlowRunResult result = await Run(Image(searchTimeoutMs: 500, stepTimeoutMs: 500, optional: true));

        AssertFailed(result, StepFailureKind.StepTimedOut, 0);
    }

    [Fact]
    public async Task Step_deadline_expiring_during_a_wait_fails_the_step()
    {
        FlowRunResult result = await Run(Wait(durationMs: 5_000, stepTimeoutMs: 1_000));

        AssertFailed(result, StepFailureKind.StepTimedOut, 0);
        Assert.Equal(Ms(1_000), _time.Elapsed);
    }

    [Fact]
    public async Task Step_deadline_covers_the_clicks()
    {
        _finder.Script = _ => FindResult.Match(Point);
        _input.Hook = _ => _time.Advance(Ms(600));

        FlowRunResult result = await Run(Image(clickCount: 3, stepTimeoutMs: 500));

        AssertFailed(result, StepFailureKind.StepTimedOut, 0);
        Assert.Single(_input.Clicks);
    }

    [Fact]
    public async Task Each_step_gets_its_own_step_deadline()
    {
        FlowRunResult result = await Run(Wait(800, 1_000), Wait(800, 1_000));

        Assert.Equal(FlowRunStatus.Completed, result.Status);
        Assert.Equal(Ms(1_600), _time.Elapsed);
    }

    // --- optional ---

    [Fact]
    public async Task Optional_step_is_skipped_when_the_search_times_out_and_the_flow_continues()
    {
        _finder.Script = n => FindResult.NoMatch;

        FlowRunResult result = await Run(Image(optional: true, searchTimeoutMs: 400), Wait(100));

        Assert.Equal(FlowRunStatus.Completed, result.Status);
        Assert.Equal([StepOutcome.Skipped, StepOutcome.Completed], result.Steps.Select(s => s.Outcome));
        Assert.Empty(_input.Clicks);
        Assert.Equal(Ms(500), _time.Elapsed);
    }

    [Fact]
    public async Task Optional_step_that_matches_still_clicks()
    {
        _finder.Script = _ => FindResult.Match(Point);

        FlowRunResult result = await Run(Image(optional: true));

        Assert.Equal(StepOutcome.Completed, Assert.Single(result.Steps).Outcome);
        Assert.Equal([Point], _input.Clicks);
    }

    [Fact]
    public async Task Optional_step_is_not_skipped_when_the_step_deadline_expires_first()
    {
        FlowRunResult result = await Run(Image(optional: true, searchTimeoutMs: 10_000, stepTimeoutMs: 300), Wait());

        AssertFailed(result, StepFailureKind.StepTimedOut, 0);
        Assert.Single(result.Steps);
    }

    [Fact]
    public async Task Optional_step_is_not_skipped_for_a_missing_asset()
    {
        FlowRunResult result = await Run(Image(image: "missing.png", optional: true));

        AssertFailed(result, StepFailureKind.AssetInvalid, 0);
        Assert.Equal(0, _capture.Count);
    }

    [Fact]
    public async Task Optional_step_is_not_skipped_for_a_capture_error()
    {
        _capture.Hook = (_, _) => throw new InvalidOperationException("capture broke");

        FlowRunResult result = await Run(Image(optional: true));

        AssertFailed(result, StepFailureKind.CaptureFailed, 0);
    }

    [Fact]
    public async Task Optional_step_is_not_skipped_for_a_finder_error()
    {
        _finder.Script = _ => throw new InvalidOperationException("finder broke");

        FlowRunResult result = await Run(Image(optional: true));

        AssertFailed(result, StepFailureKind.FinderFailed, 0);
    }

    // --- fail fast ---

    [Fact]
    public async Task Capture_error_fails_immediately_without_retry_and_stops_the_flow()
    {
        var error = new InvalidOperationException("capture broke");
        _capture.Hook = (_, _) => throw error;

        FlowRunResult result = await Run(Image(), Wait());

        AssertFailed(result, StepFailureKind.CaptureFailed, 0);
        Assert.Same(error, result.Failure!.Exception);
        Assert.Equal(1, _capture.Count);
        Assert.Equal(0, _finder.Count);
        Assert.Single(result.Steps);
        Assert.Equal(TimeSpan.Zero, _time.Elapsed);
    }

    [Fact]
    public async Task Finder_error_fails_immediately_without_retry()
    {
        var error = new InvalidOperationException("finder broke");
        _finder.Script = _ => throw error;

        FlowRunResult result = await Run(Image(), Image());

        AssertFailed(result, StepFailureKind.FinderFailed, 0);
        Assert.Same(error, result.Failure!.Exception);
        Assert.Equal(1, _capture.Count);
        Assert.Equal(1, _finder.Count);
        Assert.Empty(_input.Clicks);
    }

    [Fact]
    public async Task Error_after_a_no_match_retry_still_fails_immediately()
    {
        _finder.Script = n => n < 2 ? FindResult.NoMatch : throw new InvalidOperationException("finder broke");

        FlowRunResult result = await Run(Image());

        AssertFailed(result, StepFailureKind.FinderFailed, 0);
        Assert.Equal(2, _finder.Count);
    }

    [Fact]
    public async Task Adapter_cancellation_exception_not_caused_by_the_runner_is_a_failure()
    {
        _capture.Hook = (_, _) => throw new OperationCanceledException("adapter's own");

        FlowRunResult result = await Run(Image());

        AssertFailed(result, StepFailureKind.CaptureFailed, 0);
    }

    [Fact]
    public async Task Invalid_asset_fails_before_any_capture()
    {
        FlowRunResult result = await Run(Image(image: "../outside.png"));

        AssertFailed(result, StepFailureKind.AssetInvalid, 0);
        Assert.Equal(0, _capture.Count);
        Assert.Empty(_input.Clicks);
    }

    [Fact]
    public async Task Failure_in_a_later_step_keeps_earlier_results()
    {
        _finder.Script = _ => FindResult.Match(Point);
        _input.Hook = n => throw new InvalidOperationException("click broke");

        FlowRunResult result = await Run(Wait(10), Image(), Wait(10));

        AssertFailed(result, StepFailureKind.InputFailed, 1);
        Assert.Equal([StepOutcome.Completed, StepOutcome.Failed], result.Steps.Select(s => s.Outcome));
    }

    // --- clicks ---

    [Fact]
    public async Task Click_count_clicks_sequentially_at_the_same_point_without_searching_again()
    {
        _finder.Script = _ => FindResult.Match(Point);

        FlowRunResult result = await Run(Image(clickCount: 3));

        Assert.Equal(FlowRunStatus.Completed, result.Status);
        Assert.Equal([Point, Point, Point], _input.Clicks);
        Assert.Equal(1, _capture.Count);
        Assert.Equal(1, _finder.Count);
    }

    [Fact]
    public async Task Click_error_stops_the_step_without_retrying_the_click()
    {
        _finder.Script = _ => FindResult.Match(Point);
        _input.Hook = n =>
        {
            if (n == 2)
            {
                throw new InvalidOperationException("click broke");
            }
        };

        FlowRunResult result = await Run(Image(clickCount: 3));

        AssertFailed(result, StepFailureKind.InputFailed, 0);
        Assert.Equal(2, _input.Clicks.Count);
        Assert.Equal(1, _capture.Count);
    }

    // --- cancellation ---

    [Fact]
    public async Task Already_cancelled_token_runs_nothing()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        _finder.Script = _ => FindResult.Match(Point);

        FlowRunResult result = await _time.DriveAsync(Start(cts.Token, Image(), Wait()));

        Assert.Equal(FlowRunStatus.Cancelled, result.Status);
        Assert.Equal(StepOutcome.Cancelled, Assert.Single(result.Steps).Outcome);
        Assert.Equal(0, _capture.Count);
        Assert.Empty(_input.Clicks);
    }

    [Fact]
    public async Task Cancelling_during_a_wait_stops_the_run()
    {
        using var cts = new CancellationTokenSource();
        Task<FlowRunResult> run = Start(cts.Token, Wait(5_000), Image());

        await _time.WaitForDelayAsync();
        cts.Cancel();
        FlowRunResult result = await run;

        Assert.Equal(FlowRunStatus.Cancelled, result.Status);
        Assert.Equal(StepOutcome.Cancelled, Assert.Single(result.Steps).Outcome);
        Assert.Equal(0, _capture.Count);
        Assert.Empty(_input.Clicks);
        Assert.Equal(TimeSpan.Zero, _time.Elapsed);
    }

    [Fact]
    public async Task Cancelling_between_search_attempts_stops_without_input()
    {
        using var cts = new CancellationTokenSource();
        _finder.Script = n =>
        {
            if (n == 2)
            {
                cts.Cancel();
            }

            return FindResult.NoMatch;
        };

        FlowRunResult result = await _time.DriveAsync(Start(cts.Token, Image(), Wait()));

        Assert.Equal(FlowRunStatus.Cancelled, result.Status);
        Assert.Single(result.Steps);
        Assert.Equal(2, _capture.Count);
        Assert.Empty(_input.Clicks);
    }

    [Fact]
    public async Task Cancelling_during_an_in_flight_capture_is_cancellation_not_failure()
    {
        using var cts = new CancellationTokenSource();
        var entered = new TaskCompletionSource();
        _capture.Hook = async (_, ct) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };
        Task<FlowRunResult> run = Start(cts.Token, Image());

        await entered.Task;
        cts.Cancel();
        FlowRunResult result = await run;

        Assert.Equal(FlowRunStatus.Cancelled, result.Status);
        Assert.Null(result.Failure);
        Assert.Empty(_input.Clicks);
    }

    [Fact]
    public async Task Search_deadline_during_an_in_flight_capture_ends_the_search()
    {
        var entered = new TaskCompletionSource();
        _capture.Hook = async (_, ct) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };
        Task<FlowRunResult> run = Start(CancellationToken.None, Image(searchTimeoutMs: 1_000));

        await entered.Task;
        _time.Advance(Ms(1_000));
        FlowRunResult result = await run;

        AssertFailed(result, StepFailureKind.SearchTimedOut, 0);
    }

    [Fact]
    public async Task Cancelling_after_a_match_but_before_the_first_click_sends_no_input()
    {
        using var cts = new CancellationTokenSource();
        _finder.Script = _ =>
        {
            cts.Cancel();
            return FindResult.Match(Point);
        };

        FlowRunResult result = await _time.DriveAsync(Start(cts.Token, Image(clickCount: 2)));

        Assert.Equal(FlowRunStatus.Cancelled, result.Status);
        Assert.Empty(_input.Clicks);
    }

    [Fact]
    public async Task Cancelling_between_sequential_clicks_sends_no_further_clicks()
    {
        using var cts = new CancellationTokenSource();
        _finder.Script = _ => FindResult.Match(Point);
        _input.Hook = n =>
        {
            if (n == 2)
            {
                cts.Cancel();
            }
        };

        FlowRunResult result = await _time.DriveAsync(Start(cts.Token, Image(clickCount: 5), Image()));

        Assert.Equal(FlowRunStatus.Cancelled, result.Status);
        Assert.Equal(2, _input.Clicks.Count);
        Assert.Single(result.Steps);
        Assert.Equal(1, _capture.Count);
    }

    [Fact]
    public async Task Cancelling_after_a_step_prevents_the_next_step_from_starting()
    {
        using var cts = new CancellationTokenSource();
        _finder.Script = _ => FindResult.Match(Point);
        _input.Hook = _ => cts.Cancel();

        FlowRunResult result = await _time.DriveAsync(Start(cts.Token, Image(), Image(), Wait()));

        Assert.Equal(FlowRunStatus.Cancelled, result.Status);
        Assert.Equal([StepOutcome.Completed, StepOutcome.Cancelled], result.Steps.Select(s => s.Outcome));
        Assert.Single(_input.Clicks);
        Assert.Equal(1, _capture.Count);
    }
}
