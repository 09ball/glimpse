using Glimpse.WindowsAdapter.Validation.Worker;

namespace Glimpse.WindowsAdapter.Validation;

public interface IWorkerProcess : IDisposable
{
    Task<WorkerReport?> ReportTask { get; }

    Task ExitTask { get; }

    void RequestCancel();

    void Kill();
}

public interface IWorkerLauncher
{
    IWorkerProcess Start();
}

public sealed record HotkeyRegistration(IDisposable? Handle, string Description, string? Error)
{
    public bool Succeeded => Handle is not null && Error is null;
}

public interface IAbortHotkeyRegistrar
{
    HotkeyRegistration TryRegister(Action onPressed);
}
