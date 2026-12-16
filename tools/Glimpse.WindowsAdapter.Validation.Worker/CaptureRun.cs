using Glimpse.Adapters.Windows;
using Glimpse.Core.Running;

namespace Glimpse.WindowsAdapter.Validation.Worker;

/// <summary>Runs one capture and reduces the frame to metadata. The pixels are never copied, stored or logged.</summary>
public static class CaptureRun
{
    public static async Task<WorkerReport> RunAsync(
        ICaptureSource source,
        Func<WindowsMonitorBounds?> capturedBounds,
        Func<DisplayMetrics?> measureMetrics,
        CancellationToken cancellationToken)
    {
        try
        {
            DisplayMetrics? before = measureMetrics();
            if (before is null)
            {
                return WorkerReport.Failure("DisplayMetricsUnavailable", "the primary monitor bounds could not be measured before the capture");
            }

            Frame frame = await source.CaptureAsync(cancellationToken).ConfigureAwait(false);
            WindowsMonitorBounds? bounds = capturedBounds();
            if (bounds is not { } monitor)
            {
                return WorkerReport.Failure("MonitorBoundsUnavailable", "the adapter did not report the captured monitor bounds");
            }

            DisplayMetrics? after = measureMetrics();
            if (before is not { } first
                || after is not { } second
                || first.Scale.HasValue != second.Scale.HasValue)
            {
                return WorkerReport.Failure("DisplayMetricsUnavailable", "the primary monitor bounds or scale could not be measured on both sides of the capture");
            }

            if (first.Bounds != monitor || second.Bounds != monitor || first.Scale != second.Scale)
            {
                return WorkerReport.Failure("DisplayMetricsChanged", "the display bounds or scale changed during the capture; metadata is stale");
            }

            return new WorkerReport(
                WorkerReport.Ok,
                null,
                null,
                new FrameInfo(frame.Width, frame.Height, frame.Format.ToString(), frame.StrideBytes),
                new MonitorBoundsInfo(monitor.Left, monitor.Top, monitor.Width, monitor.Height),
                second.Scale);
        }
        catch (OperationCanceledException)
        {
            return new WorkerReport(WorkerReport.Cancelled, null, null, null, null, null);
        }
        catch (WindowsDesktopException e)
        {
            return WorkerReport.Failure(e.Failure.ToString(), e.Message);
        }
        catch (Exception e)
        {
            return WorkerReport.Failure(e.GetType().Name, e.Message);
        }
    }
}
