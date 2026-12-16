using System.Diagnostics;
using Glimpse.WindowsAdapter.Validation.Worker;

namespace Glimpse.WindowsAdapter.Validation;

/// <summary>Starts the worker executable that sits beside this app and binds it to a Job Object before use.</summary>
public sealed class ProcessWorkerLauncher : IWorkerLauncher, IDisposable
{
    private const string WorkerName = "Glimpse.WindowsAdapter.Validation.Worker";
    private WindowsJobObject? _job;

    public IWorkerProcess Start()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("the Windows adapter validation runs on Windows 11 x64 only");
        }

        string path = Path.Combine(AppContext.BaseDirectory, WorkerName + ".exe");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"worker executable not found: {path}", path);
        }

        _job ??= WindowsJobObject.Create();
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        process.Exited += (_, _) => exited.TrySetResult();
        process.Start();
        try
        {
            _job.Assign(process.Handle);
        }
        catch
        {
            // Without the Job Object the worker could be orphaned, so it must not keep running.
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
            }

            process.Dispose();
            throw;
        }

        return new ProcessWorker(process, exited.Task);
    }

    public void Dispose() => _job?.Dispose();

    private sealed class ProcessWorker : IWorkerProcess
    {
        private readonly Process _process;

        public ProcessWorker(Process process, Task exitTask)
        {
            _process = process;
            ExitTask = exitTask;
            ReportTask = ReadReportAsync(process.StandardOutput);
        }

        public Task<WorkerReport?> ReportTask { get; }

        public Task ExitTask { get; }

        public void RequestCancel()
        {
            _process.StandardInput.WriteLine(WorkerProtocol.CancelCommand);
            _process.StandardInput.Flush();
        }

        public void Kill() => _process.Kill(entireProcessTree: true);

        public void Dispose() => _process.Dispose();

        private static async Task<WorkerReport?> ReadReportAsync(StreamReader output)
        {
            try
            {
                string? line;
                while ((line = await output.ReadLineAsync().ConfigureAwait(false)) is not null)
                {
                    if (WorkerProtocol.TryParse(line) is { } report)
                    {
                        return report;
                    }
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
            {
            }

            return null;
        }
    }
}
