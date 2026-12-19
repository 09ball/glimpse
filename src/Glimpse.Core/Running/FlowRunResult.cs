using Glimpse.Core.Flows;

namespace Glimpse.Core.Running;

public enum StepOutcome
{
    Completed,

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

public sealed record StepResult(int Index, StepOutcome Outcome, StepFailure? Failure = null);

public enum FlowRunStatus
{
    Completed,
    Failed,
    Cancelled,
}

public sealed record FlowRunResult(FlowRunStatus Status, IReadOnlyList<StepResult> Steps)
{
    public StepFailure? Failure => Status == FlowRunStatus.Failed ? Steps[^1].Failure : null;
}

public interface IFlowRunner
{
    Task<FlowRunResult> RunAsync(Flow flow, string flowDirectory, CancellationToken cancellationToken);
}
