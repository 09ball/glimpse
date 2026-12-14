namespace Glimpse.Core.Flows;

/// <summary>A loaded, normalized flow (format v1). Every default has already been applied.</summary>
public sealed record Flow(int FormatVersion, IReadOnlyList<FlowStep> Steps);

/// <summary>A single flow step. <see cref="StepTimeoutMs"/> is the total deadline for the step.</summary>
public abstract record FlowStep(int StepTimeoutMs);

/// <summary>Find an image on screen and click it. <see cref="Image"/> is relative to the flow file.</summary>
public sealed record ImageStep(
    string Image,
    double Threshold,
    int SearchTimeoutMs,
    bool Optional,
    int ClickCount,
    int StepTimeoutMs) : FlowStep(StepTimeoutMs);

/// <summary>Wait for a fixed duration.</summary>
public sealed record WaitStep(int DurationMs, int StepTimeoutMs) : FlowStep(StepTimeoutMs);
