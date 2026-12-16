using Glimpse.WindowsAdapter.Validation.Worker;

namespace Glimpse.WindowsAdapter.Validation.Tests;

internal sealed class FakeWorker : IWorkerProcess
{
    private readonly TaskCompletionSource<WorkerReport?> _report = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<WorkerReport?> ReportTask => _report.Task;

    public Task ExitTask => _exit.Task;

    public int CancelCount { get; private set; }

    public int KillCount { get; private set; }

    public bool Disposed { get; private set; }

    public Action<FakeWorker>? OnCancel { get; set; }

    public Action<FakeWorker>? OnKill { get; set; }

    public void Report(WorkerReport? report) => _report.TrySetResult(report);

    public void Exit() => _exit.TrySetResult();

    public void RequestCancel()
    {
        CancelCount++;
        OnCancel?.Invoke(this);
    }

    public void Kill()
    {
        KillCount++;
        OnKill?.Invoke(this);
    }

    public void Dispose() => Disposed = true;
}

internal sealed class FakeLauncher : IWorkerLauncher
{
    private readonly TaskCompletionSource<FakeWorker> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int StartCount { get; private set; }

    public FakeWorker Worker { get; } = new();

    public Exception? StartError { get; set; }

    public Task<FakeWorker> Started => _started.Task;

    public IWorkerProcess Start()
    {
        StartCount++;
        if (StartError is { } error)
        {
            throw error;
        }

        _started.TrySetResult(Worker);
        return Worker;
    }
}

internal sealed class FakeHotkeys : IAbortHotkeyRegistrar
{
    public string? Error { get; set; }

    public bool Disposed { get; private set; }

    public Action? Pressed { get; private set; }

    public HotkeyRegistration TryRegister(Action onPressed)
    {
        Pressed = onPressed;
        return Error is null
            ? new HotkeyRegistration(new Handle(this), "Test+Key", null)
            : new HotkeyRegistration(null, "Test+Key", Error);
    }

    private sealed class Handle(FakeHotkeys owner) : IDisposable
    {
        public void Dispose() => owner.Disposed = true;
    }
}

internal static class Samples
{
    public static readonly ValidationDeadlines Fast =
        new(TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(150));

    public static readonly ValidationDeadlines ShortCapture =
        new(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(150));

    public static WorkerReport Ok(double? scale = 1.25) => new(
        WorkerReport.Ok,
        null,
        null,
        new FrameInfo(1920, 1080, "Bgr24", 5760),
        new MonitorBoundsInfo(0, 0, 1920, 1080),
        scale);

    public static CaptureController Controller(FakeLauncher launcher, FakeHotkeys? hotkeys = null, ValidationDeadlines? deadlines = null)
    {
        var controller = new CaptureController(launcher, hotkeys ?? new FakeHotkeys(), deadlines ?? Fast);
        controller.Enable();
        return controller;
    }

    public static async Task<T> Within<T>(Task<T> task)
    {
        Task finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.True(finished == task, "the operation did not finish in time");
        return await task;
    }
}
