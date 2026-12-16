using Glimpse.Adapters.Windows;
using Glimpse.WindowsAdapter.Validation.Worker;

// One production-adapter session, one capture, one JSON metadata line on stdout, then exit. Started and
// supervised by the validation app. Cancel by writing "cancel" to stdin (closing stdin also cancels).
using var cancellation = new CancellationTokenSource();
_ = Task.Run(() =>
{
    try
    {
        string? line;
        while ((line = Console.In.ReadLine()) is not null)
        {
            if (line.Trim() == WorkerProtocol.CancelCommand)
            {
                break;
            }
        }
    }
    catch (IOException)
    {
    }

    cancellation.Cancel();
});

WorkerReport report;
try
{
    using WindowsDesktopSession session = WindowsDesktopSession.Create();
    report = await CaptureRun.RunAsync(
        session.CaptureSource,
        () => session.LastCapturedBounds,
        DisplayScale.MeasurePrimary,
        cancellation.Token);
}
catch (WindowsDesktopException e)
{
    report = WorkerReport.Failure(e.Failure.ToString(), e.Message);
}
catch (Exception e)
{
    report = WorkerReport.Failure(e.GetType().Name, e.Message);
}

Console.Out.WriteLine(WorkerProtocol.Serialize(report));
Console.Out.Flush();
return report.Status == WorkerReport.Ok ? 0 : 1;
