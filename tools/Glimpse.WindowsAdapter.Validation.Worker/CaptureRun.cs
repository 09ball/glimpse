using Glimpse.Adapters.Windows;
using Glimpse.Core.Running;

namespace Glimpse.WindowsAdapter.Validation.Worker;

/// <summary>Runs one capture and reduces the frame to metadata. The pixels are never copied, stored or logged.</summary>
public static class CaptureRun
{
    public static async Task<WorkerReport> RunAsync(
        ICaptureSource source,
        Func<WindowsMonitorBounds?> capturedBounds,
        Func<double?> measureScale,
        CancellationToken cancellationToken)
    {
        try
        {
            Frame frame = await source.CaptureAsync(cancellationToken).ConfigureAwait(false);
            WindowsMonitorBounds? bounds = capturedBounds();
            if (bounds is not { } monitor)
            {
                return WorkerReport.Failure("MonitorBoundsUnavailable", "the adapter did not report the captured monitor bounds");
            }

            return new WorkerReport(
                WorkerReport.Ok,
                null,
                null,
                new FrameInfo(frame.Width, frame.Height, frame.Format.ToString(), frame.StrideBytes),
                new MonitorBoundsInfo(monitor.Left, monitor.Top, monitor.Width, monitor.Height),
                measureScale());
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
