namespace Glimpse.Adapters.Windows;

public enum WindowsDesktopFailure
{
    UnsupportedPlatform,
    StartupFailed,
    WorkerFaulted,
    SessionFaulted,
    MonitorEnumerationFailed,
    MonitorInfoFailed,
    MonitorCallbackFailed,
    PrimaryMonitorMissing,
    PrimaryMonitorAmbiguous,
    InvalidMonitorBounds,
    CaptureTooLarge,
    CaptureFailed,
    CleanupFailed,
    NoCapturedFrame,
    InvalidCoordinates,
    StaleGeometry,
    CursorMoveFailed,
    CursorVerificationFailed,

    InputRejected,

    InputPartiallyDelivered,

    InputDeliveryUncertain,

    InputFaulted,
}

internal enum WindowsDesktopFaultScope
{
    None,
    Input,
    Session,
}

public sealed class WindowsDesktopException : Exception
{
    private readonly List<Exception> _cleanupErrors = [];

    public WindowsDesktopException(WindowsDesktopFailure failure, string message, Exception? inner = null, int? nativeError = null)
        : base(nativeError is { } code ? $"{message} (Win32 error {code})" : message, inner)
    {
        Failure = failure;
        NativeError = nativeError;
    }

    public WindowsDesktopFailure Failure { get; }

    public int? NativeError { get; }

    public IReadOnlyList<Exception> CleanupErrors => _cleanupErrors;

    internal WindowsDesktopFaultScope FaultScope { get; set; }

    internal void AttachCleanupErrors(IEnumerable<Exception> errors) => _cleanupErrors.AddRange(errors);
}
