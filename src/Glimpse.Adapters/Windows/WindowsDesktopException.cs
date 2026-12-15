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

    /// <summary>SendInput accepted nothing. No button event was delivered and input stays usable.</summary>
    InputRejected,

    /// <summary>Only the button-down event was delivered. A button-up was sent and confirmed.</summary>
    InputPartiallyDelivered,

    /// <summary>SendInput reported an unexpected result or threw. A button-up was sent and confirmed.</summary>
    InputDeliveryUncertain,

    /// <summary>The button state could not be confirmed released. Input is disabled for the session.</summary>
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
