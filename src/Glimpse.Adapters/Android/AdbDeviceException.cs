namespace Glimpse.Adapters.Android;

/// <summary>Why an ADB capture or input operation failed.</summary>
public enum AdbDeviceFailure
{
    /// <summary>The configured serial is empty or contains characters that are not allowed.</summary>
    InvalidSerial,

    /// <summary>The ADB server does not list the configured serial.</summary>
    DeviceNotFound,

    /// <summary>The device is listed as offline (or still connecting).</summary>
    DeviceOffline,

    /// <summary>The device is listed as unauthorized: the on-device USB debugging prompt is not accepted.</summary>
    DeviceUnauthorized,

    /// <summary>The device is listed in a state in which it cannot serve requests (bootloader, recovery, ...) or twice.</summary>
    DeviceUnavailable,

    /// <summary>Connecting to, or talking to, the ADB server failed, or the connection dropped.</summary>
    TransportFailed,

    /// <summary>The per-operation safety timeout expired.</summary>
    Timeout,

    /// <summary>The screenshot is malformed, truncated or over a capture limit.</summary>
    InvalidScreenshot,

    /// <summary>A tap was refused before sending: the point is negative or outside the last captured frame.</summary>
    InvalidCoordinates,

    /// <summary>A tap was requested before any frame was captured, so its bounds are unknown.</summary>
    NoFrameBounds,

    /// <summary>
    /// The tap request may have reached the device, but the outcome is unknown (transport failure, timeout or
    /// unexpected output after the request was sent). The adapter does not retry; a tap may or may not have occurred.
    /// </summary>
    TapDeliveryUncertain,
}

/// <summary>An ADB capture or input operation failed. The runner maps it to a capture or input failure.</summary>
public sealed class AdbDeviceException(AdbDeviceFailure failure, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public AdbDeviceFailure Failure { get; } = failure;
}
