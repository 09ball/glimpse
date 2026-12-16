using Glimpse.WindowsAdapter.Validation.Worker;

namespace Glimpse.WindowsAdapter.Validation;

/// <summary>A started worker process. <see cref="ExitTask"/> completes only once the process has really exited.</summary>
public interface IWorkerProcess : IDisposable
{
    /// <summary>The first well-formed report on stdout, or null if stdout ended without one.</summary>
    Task<WorkerReport?> ReportTask { get; }

    Task ExitTask { get; }

    /// <summary>Asks the worker to cancel cooperatively. Sends no mouse or keyboard input.</summary>
    void RequestCancel();

    /// <summary>Terminates the worker and its children.</summary>
    void Kill();
}

public interface IWorkerLauncher
{
    /// <summary>Starts one worker, already bound to the Job Object. Throws if that cannot be guaranteed.</summary>
    IWorkerProcess Start();
}

/// <param name="Handle">Disposing it unregisters the hotkey. Null when registration failed.</param>
public sealed record HotkeyRegistration(IDisposable? Handle, string Description, string? Error)
{
    public bool Succeeded => Handle is not null && Error is null;
}

public interface IAbortHotkeyRegistrar
{
    /// <summary>Registers a passive global hotkey. It must not install hooks or inject input.</summary>
    HotkeyRegistration TryRegister(Action onPressed);
}
