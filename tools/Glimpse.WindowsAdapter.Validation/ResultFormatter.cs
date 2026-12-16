using System.Globalization;
using Glimpse.WindowsAdapter.Validation.Worker;

namespace Glimpse.WindowsAdapter.Validation;

/// <summary>Turns worker metadata into display text. Missing measurements read "Unavailable", never a guess.</summary>
public static class ResultFormatter
{
    public const string Unavailable = "Unavailable";
    public const string NotCaptured = "Not measured (no capture has run)";

    public static string Monitor(WorkerReport? report) =>
        report?.Monitor is { } m
            ? $"Primary monitor (as reported by the adapter at capture time); origin ({m.Left}, {m.Top}); {m.Width} x {m.Height} physical pixels"
            : NotCaptured;

    public static string Frame(WorkerReport? report) =>
        report?.Frame is { } f
            ? $"{f.Width} x {f.Height}; format {f.PixelFormat}; stride {f.StrideBytes} bytes"
            : NotCaptured;

    public static string Scale(WorkerReport? report)
    {
        if (report is null || report.Status != WorkerReport.Ok)
        {
            return NotCaptured;
        }

        return report.DisplayScale is { } scale
            ? string.Create(CultureInfo.InvariantCulture, $"{scale * 100:0.#}% (measured from Windows DPI)")
            : Unavailable;
    }

    public static string StateLabel(CaptureState state) => state switch
    {
        CaptureState.Idle => "READY (no capture has run)",
        CaptureState.Capturing => "CAPTURING",
        CaptureState.Cancelling => "CANCELLING",
        CaptureState.Success => "SUCCESS",
        CaptureState.Error => "ERROR",
        CaptureState.Cancelled => "CANCELLED",
        CaptureState.TimedOut => "TIMEOUT",
        CaptureState.Hung => "HUNG/INCOMPLETE",
        _ => state.ToString(),
    };
}
