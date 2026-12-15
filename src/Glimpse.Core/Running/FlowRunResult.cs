using Glimpse.Core.Flows;

namespace Glimpse.Core.Running;

/// <summary>How one step ended.</summary>
public enum StepOutcome
{
    Completed,

    /// <summary>An optional image step found no match before its search deadline.</summary>
    Skipped,

    Failed,

    Cancelled,
}

public enum StepFailureKind
{
    AssetInvalid,

    SearchTimedOut,

    StepTimedOut,

    CaptureFailed,
    FinderFailed,
    InputFailed,
}

public sealed record StepFailure(StepFailureKind Kind, string Message, Exception? Exception = null);

/// <summary>The outcome of one executed step. <see cref="Index"/> is the position in the flow.</summary>
public sealed record StepResult(int Index, StepOutcome Outcome, StepFailure? Failure = null);

public enum FlowRunStatus
{
    Completed,
    Failed,
    Cancelled,
}

/// <summary>
/// The result of a run. <see cref="Steps"/> lists only the steps that were started, in order. A failed or
/// cancelled run ends with that step; later steps are never started.
/// </summary>
public sealed record FlowRunResult(FlowRunStatus Status, IReadOnlyList<StepResult> Steps)
{
    public StepFailure? Failure => Status == FlowRunStatus.Failed ? Steps[^1].Failure : null;
}

public interface IFlowRunner
{
    /// <summary>
    /// Runs <paramref name="flow"/>, stopping at the first failure. Step failures and cancellation are
    /// reported in the result, not thrown.
    /// </summary>
    /// <param name="flowDirectory">The directory image paths are relative to (the flow file's directory).</param>
    Task<FlowRunResult> RunAsync(Flow flow, string flowDirectory, CancellationToken cancellationToken);
}
