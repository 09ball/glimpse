namespace Glimpse.Core.Flows;

public static class FlowFormat
{
    public const int CurrentVersion = 1;
}

/// <summary>
/// Flow v1 defaults and limits. These must match docs/flow-v1.schema.json and docs/spec.md;
/// tests enforce that.
/// </summary>
public static class FlowDefaults
{
    public const double Threshold = 0.80;
    public const int SearchTimeoutMs = 10_000;
    public const bool Optional = false;
    public const int ClickCount = 1;
    public const int WaitDurationMs = 1_000;
    public const int StepTimeoutMs = 30_000;

    public const double MinThreshold = 0.0;
    public const double MaxThreshold = 1.0;
    public const int MinClickCount = 1;
    public const int MaxClickCount = 10;
}
