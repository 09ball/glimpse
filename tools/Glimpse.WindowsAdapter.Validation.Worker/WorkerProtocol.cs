using System.Text.Json;

namespace Glimpse.WindowsAdapter.Validation.Worker;

public sealed record MonitorBoundsInfo(int Left, int Top, int Width, int Height);

public sealed record FrameInfo(int Width, int Height, string PixelFormat, int StrideBytes);

// Metadata only: no pixel data or file path crosses the process boundary.
public sealed record WorkerReport(
    string Status,
    string? ErrorKind,
    string? ErrorMessage,
    FrameInfo? Frame,
    MonitorBoundsInfo? Monitor,
    double? DisplayScale)
{
    public const string Ok = "ok";
    public const string Error = "error";
    public const string Cancelled = "cancelled";

    public static WorkerReport Failure(string kind, string message) => new(Error, kind, message, null, null, null);
}

public static class WorkerProtocol
{
    public const string CancelCommand = "cancel";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    public static string Serialize(WorkerReport report) => JsonSerializer.Serialize(report, Options);

    public static WorkerReport? TryParse(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        try
        {
            WorkerReport? report = JsonSerializer.Deserialize<WorkerReport>(line, Options);
            return report is { Status: WorkerReport.Ok or WorkerReport.Error or WorkerReport.Cancelled } ? report : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
