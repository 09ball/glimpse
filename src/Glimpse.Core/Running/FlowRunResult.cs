using Glimpse.Core.Flows;

namespace Glimpse.Core.Running;

/// <summary>How one step ended.</summary>
public enum StepOutcome
{
    /// <summary>The step did what it was asked to do.</summary>
    Completed,

    /// <summary>An optional image step found no match before its search deadline.</summary>
    Skipped,

    /// <summary>The step failed; see <see cref="StepResult.Failure"/>.</summary>
    Failed,

    /// <summary>The caller's cancellation token was cancelled.</summary>
    Cancelled,
}

/// <summary>Why a step failed.</summary>
public enum StepFailureKind
{
    /// <summary>The image asset is missing or invalid.</summary>
    AssetInvalid,

    /// <summary>A non-optional image step found no match before its search deadline.</summary>
    SearchTimedOut,

    /// <summary>The step's total deadline expired.</summary>
    StepTimedOut,

    CaptureFailed,
    FinderFailed,
    InputFailed,
}

/// <summary>Details of a step failure. <see cref="Exception"/> is set for adapter errors.</summary>
public sealed record StepFailure(StepFailureKind Kind, string Message, Exception? Exception = null);

/// <summary>The outcome of one executed step. <see cref="Index"/> is the position in the flow.</summary>
public sealed record StepResult(int Index, StepOutcome Outcome, StepFailure? Failure = null);

/// <summary>How a run ended.</summary>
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
    /// <summary>The failure that ended the run, or null.</summary>
    public StepFailure? Failure => Status == FlowRunStatus.Failed ? Steps[^1].Failure : null;
}

/// <summary>Runs a flow's steps sequentially.</summary>
public interface IFlowRunner
{
    /// <summary>
    /// Runs <paramref name="flow"/>, stopping at the first failure. Step failures and cancellation are
    /// reported in the result, not thrown.
    /// </summary>
    /// <param name="flowDirectory">The directory image paths are relative to (the flow file's directory).</param>
    Task<FlowRunResult> RunAsync(Flow flow, string flowDirectory, CancellationToken cancellationToken);
}
