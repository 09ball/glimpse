using Glimpse.WindowsAdapter.Validation.Worker;

namespace Glimpse.WindowsAdapter.Validation;

public enum CaptureState
{
    Idle,
    Capturing,
    Cancelling,
    Success,
    Error,
    Cancelled,
    TimedOut,

    /// <summary>The worker could not be confirmed exited. Capture stays disabled.</summary>
    Hung,
}

public sealed record CaptureOutcome(CaptureState State, string Message, WorkerReport? Report);

/// <summary>
/// Supervises one worker at a time. The worker is the only place pixels exist; this class only ever sees the
/// metadata report. Priority when several things happen at once: cancel, then deadline, then the report.
/// A report that arrives after a cancel or timeout is discarded and can never become a success.
/// </summary>
public sealed class CaptureController : IAsyncDisposable
{
    private readonly IWorkerLauncher _launcher;
    private readonly IAbortHotkeyRegistrar _hotkeys;
    private readonly ValidationDeadlines _deadlines;
    private readonly object _gate = new();
    private IDisposable? _hotkey;
    private CaptureState _state = CaptureState.Idle;
    private TaskCompletionSource? _cancelRequest;
    private Task<CaptureOutcome>? _running;
    private bool _hung;
    private bool _disposed;
    private IWorkerProcess? _unconfirmedWorker;

    public CaptureController(IWorkerLauncher launcher, IAbortHotkeyRegistrar hotkeys, ValidationDeadlines deadlines)
    {
        _launcher = launcher;
        _hotkeys = hotkeys;
        _deadlines = deadlines;
    }

    public event Action<CaptureState>? StateChanged;

    public CaptureState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public string HotkeyDescription { get; private set; } = "none";

    /// <summary>Why capture is disabled by hotkey registration, or null.</summary>
    public string? HotkeyError { get; private set; }

    public bool HotkeyRegistered => _hotkey is not null;

    /// <summary>False after dispose if a worker could not be confirmed terminated.</summary>
    public bool DisposedCleanly { get; private set; }

    public bool CanCapture
    {
        get
        {
            lock (_gate)
            {
                return CanCaptureLocked;
            }
        }
    }

    private bool CanCaptureLocked => _hotkey is not null && !_hung && !_disposed && _running is null;

    /// <summary>Registers the abort hotkey. Capture stays refused until this succeeds.</summary>
    public bool Enable()
    {
        lock (_gate)
        {
            if (_hotkey is not null)
            {
                return true;
            }

            HotkeyRegistration registration;
            try
            {
                registration = _hotkeys.TryRegister(() => Cancel());
            }
            catch (Exception e)
            {
                registration = new HotkeyRegistration(null, "unknown", $"hotkey registration threw: {e.Message}");
            }

            HotkeyDescription = registration.Description;
            if (registration.Succeeded)
            {
                _hotkey = registration.Handle;
                HotkeyError = null;
                return true;
            }

            registration.Handle?.Dispose();
            HotkeyError = registration.Error ?? "hotkey registration failed";
            return false;
        }
    }

    /// <summary>Starts one capture. Throws if capture is not currently allowed (including a capture already running).</summary>
    public Task<CaptureOutcome> CaptureAsync()
    {
        TaskCompletionSource request;
        TaskCompletionSource<CaptureOutcome> done;
        lock (_gate)
        {
            if (!CanCaptureLocked)
            {
                throw new InvalidOperationException(
                    _hotkey is null ? "capture is refused: the abort hotkey is not registered"
                    : _hung ? "capture is disabled: a worker could not be confirmed terminated"
                    : _disposed ? "the controller is disposed"
                    : "a capture is already running");
            }

            request = _cancelRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            done = new TaskCompletionSource<CaptureOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            _running = done.Task;
            _state = CaptureState.Capturing;
        }

        StateChanged?.Invoke(CaptureState.Capturing);
        _ = RunAsync(request, done);
        return done.Task;
    }

    /// <summary>Requests cancellation of the running capture. Returns false if none is running.</summary>
    public bool Cancel()
    {
        TaskCompletionSource? request;
        lock (_gate)
        {
            if (_running is null || _state != CaptureState.Capturing)
            {
                return false;
            }

            request = _cancelRequest;
        }

        return request?.TrySetResult() ?? false;
    }

    public async ValueTask DisposeAsync()
    {
        Task<CaptureOutcome>? running;
        IDisposable? hotkey;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            running = _running;
            hotkey = _hotkey;
            _hotkey = null;
        }

        hotkey?.Dispose();
        _cancelRequest?.TrySetResult();
        if (running is not null)
        {
            try
            {
                await running.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        DisposedCleanly = !_hung;
        _unconfirmedWorker?.Dispose();
    }

    private void SetState(CaptureState state)
    {
        lock (_gate)
        {
            _state = state;
        }

        StateChanged?.Invoke(state);
    }

    private async Task RunAsync(TaskCompletionSource cancelRequest, TaskCompletionSource<CaptureOutcome> done)
    {
        await Task.Yield();
        CaptureOutcome outcome;
        try
        {
            outcome = await SuperviseAsync(cancelRequest).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            outcome = new CaptureOutcome(CaptureState.Error, $"unexpected supervisor failure: {e.Message}", null);
        }

        lock (_gate)
        {
            _running = null;
            _hung = outcome.State == CaptureState.Hung;
            _state = outcome.State;
        }

        StateChanged?.Invoke(outcome.State);
        done.SetResult(outcome);
    }

    private async Task<CaptureOutcome> SuperviseAsync(TaskCompletionSource cancelRequest)
    {
        IWorkerProcess worker;
        try
        {
            worker = _launcher.Start();
        }
        catch (Exception e)
        {
            return new CaptureOutcome(CaptureState.Error, $"the worker could not be started: {e.Message}", null);
        }

        using var deadlineCancel = new CancellationTokenSource();
        Task deadline = Task.Delay(_deadlines.Capture, deadlineCancel.Token);
        try
        {
            await Task.WhenAny(worker.ReportTask, worker.ExitTask, cancelRequest.Task, deadline).ConfigureAwait(false);
        }
        finally
        {
            deadlineCancel.Cancel();
        }

        if (cancelRequest.Task.IsCompleted)
        {
            return await EndAsync(worker, requestCancel: true, CaptureState.Cancelled, "Capture cancelled; the worker exited and its result was discarded.").ConfigureAwait(false);
        }

        if (deadline.IsCompleted && !deadline.IsCanceled)
        {
            return await EndAsync(worker, requestCancel: true, CaptureState.TimedOut, $"Capture timed out after {_deadlines.Capture.TotalSeconds:0.#} s; the worker was stopped and its result was discarded.").ConfigureAwait(false);
        }

        // A report or a worker exit. Give stdout a moment to deliver a report that raced with the exit.
        if (!worker.ReportTask.IsCompleted)
        {
            await Task.WhenAny(worker.ReportTask, Task.Delay(_deadlines.CooperativeGrace)).ConfigureAwait(false);
        }

        WorkerReport? report = worker.ReportTask.IsCompletedSuccessfully ? worker.ReportTask.Result : null;
        ExitResult exit = await EnsureExitedAsync(worker, requestCancel: false).ConfigureAwait(false);
        if (exit == ExitResult.Unconfirmed)
        {
            return Hung(worker);
        }

        if (report is null)
        {
            return new CaptureOutcome(CaptureState.Error, "the worker exited without a valid report", null);
        }

        if (report.Status == WorkerReport.Ok && exit == ExitResult.Exited)
        {
            worker.Dispose();
            return new CaptureOutcome(CaptureState.Success, "Capture succeeded; pixels were discarded in the worker.", report);
        }

        worker.Dispose();
        string reason = report.Status == WorkerReport.Ok
            ? "the worker had to be terminated after reporting, so the result is not trusted"
            : report.ErrorMessage ?? $"the worker reported {report.Status}";
        return new CaptureOutcome(CaptureState.Error, reason, report.Status == WorkerReport.Ok ? null : report);
    }

    private async Task<CaptureOutcome> EndAsync(IWorkerProcess worker, bool requestCancel, CaptureState state, string message)
    {
        SetState(CaptureState.Cancelling);
        ExitResult exit = await EnsureExitedAsync(worker, requestCancel).ConfigureAwait(false);
        if (exit == ExitResult.Unconfirmed)
        {
            return Hung(worker);
        }

        worker.Dispose();
        return new CaptureOutcome(state, message, null);
    }

    private CaptureOutcome Hung(IWorkerProcess worker)
    {
        _unconfirmedWorker = worker;
        return new CaptureOutcome(
            CaptureState.Hung,
            "HUNG/INCOMPLETE: the worker could not be confirmed terminated. Capture is disabled. Windows is expected to end it when this app exits (Job Object), but that is not confirmed.",
            null);
    }

    private enum ExitResult
    {
        Exited,
        Killed,
        Unconfirmed,
    }

    private async Task<ExitResult> EnsureExitedAsync(IWorkerProcess worker, bool requestCancel)
    {
        if (worker.ExitTask.IsCompleted)
        {
            return ExitResult.Exited;
        }

        if (requestCancel)
        {
            try
            {
                worker.RequestCancel();
            }
            catch
            {
            }
        }

        if (await WaitAsync(worker.ExitTask, _deadlines.CooperativeGrace).ConfigureAwait(false))
        {
            return ExitResult.Exited;
        }

        try
        {
            worker.Kill();
        }
        catch
        {
        }

        return await WaitAsync(worker.ExitTask, _deadlines.ExitAfterKill).ConfigureAwait(false)
            ? ExitResult.Killed
            : ExitResult.Unconfirmed;
    }

    private static async Task<bool> WaitAsync(Task task, TimeSpan timeout)
    {
        using var cancel = new CancellationTokenSource();
        Task finished = await Task.WhenAny(task, Task.Delay(timeout, cancel.Token)).ConfigureAwait(false);
        cancel.Cancel();
        return finished == task && task.IsCompletedSuccessfully;
    }
}
