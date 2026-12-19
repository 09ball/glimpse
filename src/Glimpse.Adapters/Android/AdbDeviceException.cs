namespace Glimpse.Adapters.Android;

public enum AdbDeviceFailure
{
    InvalidSerial,

    DeviceNotFound,

    DeviceOffline,

    DeviceUnauthorized,

    DeviceUnavailable,

    TransportFailed,

    Timeout,

    InvalidScreenshot,

    InvalidCoordinates,

    NoFrameBounds,

    // The tap may have reached the device but the outcome is unknown. It is not retried.
    TapDeliveryUncertain,
}

public sealed class AdbDeviceException(AdbDeviceFailure failure, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public AdbDeviceFailure Failure { get; } = failure;
}
