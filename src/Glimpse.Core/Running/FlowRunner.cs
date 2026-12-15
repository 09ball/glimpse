using Glimpse.Core.Flows;

namespace Glimpse.Core.Running;

/// <summary>
/// Sequential Flow v1 runner. Semantics are in docs/spec.md ("Runtime semantics"). Timing is plain and
/// deterministic: a fixed retry delay and plain deadlines.
/// </summary>
public sealed class FlowRunner : IFlowRunner
{
    /// <summary>Fixed delay between image search attempts. Not configurable.</summary>
    public static readonly TimeSpan SearchRetryInterval = TimeSpan.FromMilliseconds(150);

    private readonly ICaptureSource _capture;
    private readonly IFinder _finder;
    private readonly IInputController _input;
    private readonly TimeProvider _time;

    public FlowRunner(ICaptureSource capture, IFinder finder, IInputController input, TimeProvider? timeProvider = null)
    {
        _capture = capture;
        _finder = finder;
        _input = input;
        _time = timeProvider ?? TimeProvider.System;
    }

    public async Task<FlowRunResult> RunAsync(Flow flow, string flowDirectory, CancellationToken cancellationToken)
    {
        var results = new List<StepResult>();
        for (int i = 0; i < flow.Steps.Count; i++)
        {
            StepResult result = cancellationToken.IsCancellationRequested
                ? new StepResult(i, StepOutcome.Cancelled)
                : await RunStepAsync(i, flow.Steps[i], flowDirectory, cancellationToken).ConfigureAwait(false);
            results.Add(result);

            if (result.Outcome == StepOutcome.Failed)
            {
                return new FlowRunResult(FlowRunStatus.Failed, results);
            }

            if (result.Outcome == StepOutcome.Cancelled)
            {
                return new FlowRunResult(FlowRunStatus.Cancelled, results);
            }
        }

        return new FlowRunResult(FlowRunStatus.Completed, results);
    }

    private Task<StepResult> RunStepAsync(int index, FlowStep step, string flowDirectory, CancellationToken external)
    {
        var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(step.StepTimeoutMs), _time);
        var ctx = new StepContext(index, external, deadline);
        return step switch
        {
            WaitStep wait => RunWaitAsync(ctx, wait),
            ImageStep image => RunImageAsync(ctx, image, flowDirectory),
            _ => throw new NotSupportedException($"Unknown step type {step.GetType().Name}."),
        };
    }

    private async Task<StepResult> RunWaitAsync(StepContext ctx, WaitStep wait)
    {
        using (ctx)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(wait.DurationMs), _time, ctx.Step.Token).ConfigureAwait(false);
                return ctx.Completed();
            }
            catch (OperationCanceledException) when (ctx.Step.IsCancellationRequested)
            {
                return ctx.Interrupted()!;
            }
        }
    }

    private async Task<StepResult> RunImageAsync(StepContext ctx, ImageStep step, string flowDirectory)
    {
        using (ctx)
        {
            string? path = FlowAssetPaths.TryResolve(flowDirectory, step.Image, out string? assetError);
            if (path is null)
            {
                return ctx.Failed(StepFailureKind.AssetInvalid, $"image '{step.Image}': {assetError}");
            }

            using var searchDeadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(step.SearchTimeoutMs), _time);
            using var search = CancellationTokenSource.CreateLinkedTokenSource(ctx.Step.Token, searchDeadline.Token);
            var target = new ImageTarget(path, step.Threshold);

            MatchPoint point;
            StepFailureKind stage = StepFailureKind.CaptureFailed;
            try
            {
                while (true)
                {
                    stage = StepFailureKind.CaptureFailed;
                    Frame frame = await _capture.CaptureAsync(search.Token).ConfigureAwait(false);

                    stage = StepFailureKind.FinderFailed;
                    FindResult found = await _finder.FindAsync(frame, target, search.Token).ConfigureAwait(false);
                    if (found.Point is { } match)
                    {
                        point = match;
                        break;
                    }

                    // No match is the only outcome that retries.
                    await Task.Delay(SearchRetryInterval, _time, search.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (search.IsCancellationRequested)
            {
                // Cancellation and the step deadline outrank the search deadline.
                if (ctx.Interrupted() is { } interrupted)
                {
                    return interrupted;
                }

                return step.Optional
                    ? new StepResult(ctx.Index, StepOutcome.Skipped)
                    : ctx.Failed(StepFailureKind.SearchTimedOut, $"image '{step.Image}' not found within {step.SearchTimeoutMs} ms");
            }
            catch (Exception e)
            {
                return ctx.Failed(stage, e.Message, e);
            }

            // Clicks run at the matched point without searching again and are never retried.
            for (int click = 0; click < step.ClickCount; click++)
            {
                if (ctx.Interrupted() is { } interrupted)
                {
                    return interrupted;
                }

                try
                {
                    await _input.ClickAsync(point, ctx.Step.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ctx.Step.IsCancellationRequested)
                {
                    return ctx.Interrupted()!;
                }
                catch (Exception e)
                {
                    return ctx.Failed(StepFailureKind.InputFailed, e.Message, e);
                }
            }

            return ctx.Completed();
        }
    }

    /// <summary>Per-step cancellation state: the caller's token plus the step deadline.</summary>
    private sealed class StepContext : IDisposable
    {
        private readonly CancellationToken _external;
        private readonly CancellationTokenSource _deadline;
        private readonly CancellationTokenSource _step;

        public StepContext(int index, CancellationToken external, CancellationTokenSource deadline)
        {
            Index = index;
            _external = external;
            _deadline = deadline;
            _step = CancellationTokenSource.CreateLinkedTokenSource(external, deadline.Token);
        }

        public int Index { get; }

        /// <summary>Cancelled by the caller or by the step deadline.</summary>
        public CancellationTokenSource Step => _step;

        public StepResult Completed() => new(Index, StepOutcome.Completed);

        public StepResult Failed(StepFailureKind kind, string message, Exception? exception = null) =>
            new(Index, StepOutcome.Failed, new StepFailure(kind, message, exception));

        /// <summary>The result if the caller cancelled or the step deadline expired; the caller outranks the deadline.</summary>
        public StepResult? Interrupted()
        {
            if (_external.IsCancellationRequested)
            {
                return new StepResult(Index, StepOutcome.Cancelled);
            }

            return _deadline.IsCancellationRequested
                ? Failed(StepFailureKind.StepTimedOut, "step deadline expired")
                : null;
        }

        public void Dispose()
        {
            _step.Dispose();
            _deadline.Dispose();
        }
    }
}
