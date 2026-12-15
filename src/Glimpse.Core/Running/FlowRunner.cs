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
    private readonly IFinderFactory _finders;
    private readonly bool _ownsFinders;
    private readonly IInputController _input;
    private readonly TimeProvider _time;

    /// <summary>Uses a caller-owned finder. The runner never disposes it.</summary>
    public FlowRunner(ICaptureSource capture, IFinder finder, IInputController input, TimeProvider? timeProvider = null)
        : this(capture, new BorrowedFinderFactory(finder), ownsFinders: false, input, timeProvider)
    {
    }

    /// <summary>
    /// Creates one finder per <see cref="RunAsync"/> call, lazily at the first image step, and disposes it
    /// when the run ends.
    /// </summary>
    public FlowRunner(ICaptureSource capture, IFinderFactory finderFactory, IInputController input, TimeProvider? timeProvider = null)
        : this(capture, finderFactory, ownsFinders: true, input, timeProvider)
    {
    }

    private FlowRunner(ICaptureSource capture, IFinderFactory finders, bool ownsFinders, IInputController input, TimeProvider? timeProvider)
    {
        _capture = capture;
        _finders = finders;
        _ownsFinders = ownsFinders;
        _input = input;
        _time = timeProvider ?? TimeProvider.System;
    }

    public async Task<FlowRunResult> RunAsync(Flow flow, string flowDirectory, CancellationToken cancellationToken)
    {
        var results = new List<StepResult>();
        using var finder = new RunFinder(_finders, _ownsFinders);
        for (int i = 0; i < flow.Steps.Count; i++)
        {
            StepResult result = cancellationToken.IsCancellationRequested
                ? new StepResult(i, StepOutcome.Cancelled)
                : await RunStepAsync(i, flow.Steps[i], flowDirectory, finder, cancellationToken).ConfigureAwait(false);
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

    private Task<StepResult> RunStepAsync(int index, FlowStep step, string flowDirectory, RunFinder finder, CancellationToken external)
    {
        var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(step.StepTimeoutMs), _time);
        var ctx = new StepContext(index, external, deadline);
        return step switch
        {
            WaitStep wait => RunWaitAsync(ctx, wait),
            ImageStep image => RunImageAsync(ctx, image, flowDirectory, finder),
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

    private async Task<StepResult> RunImageAsync(StepContext ctx, ImageStep step, string flowDirectory, RunFinder finder)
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
                    FindResult found = await finder.Get().FindAsync(frame, target, search.Token).ConfigureAwait(false);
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

    /// <summary>Hands out one caller-owned finder.</summary>
    private sealed class BorrowedFinderFactory(IFinder finder) : IFinderFactory
    {
        public IFinder Create() => finder;
    }

    /// <summary>Lazily creates the run's finder and disposes it with the run if the runner owns it.</summary>
    private sealed class RunFinder(IFinderFactory factory, bool owns) : IDisposable
    {
        private IFinder? _finder;

        public IFinder Get() => _finder ??= factory.Create();

        public void Dispose()
        {
            if (owns && _finder is IDisposable disposable)
            {
                disposable.Dispose();
            }

            _finder = null;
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
