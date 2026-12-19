namespace Glimpse.Core.Flows;

public sealed record Flow(int FormatVersion, IReadOnlyList<FlowStep> Steps);

public abstract record FlowStep(int StepTimeoutMs);

public sealed record ImageStep(
    string Image,
    double Threshold,
    int SearchTimeoutMs,
    bool Optional,
    int ClickCount,
    int StepTimeoutMs) : FlowStep(StepTimeoutMs);

public sealed record WaitStep(int DurationMs, int StepTimeoutMs) : FlowStep(StepTimeoutMs);
