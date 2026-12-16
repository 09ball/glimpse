using System.Runtime.InteropServices;
using Glimpse.Core.Running;

namespace Glimpse.Adapters.Windows;

/// <summary>
/// Primary-monitor capture and left-click input for Windows 11 x64, sharing one worker thread. All coordinates
/// are physical pixels of the primary monitor. A click is checked against the monitor rectangle of the last
/// successful capture.
/// </summary>
/// <remarks>
/// The captured bounds do not prove monitor identity: the display configuration or scaling can change after the
/// geometry is re-queried, and the cursor can move after it is verified. UI Privilege Isolation and secure or
/// locked desktops can prevent input. A native call that has started cannot be cancelled. The session holds
/// one snapshot, so concurrent flows sharing it cannot tell which frame a click belongs to.
/// </remarks>
public sealed class WindowsDesktopSession : IDisposable
{
    private readonly WindowsDesktopWorker _worker;
    private readonly object _snapshotLock = new();
    private MonitorRect? _snapshot;

    internal WindowsDesktopSession(IWindowsDesktopNative native)
    {
        _worker = new WindowsDesktopWorker(native);
    }

    public ICaptureSource CaptureSource => new WindowsCaptureSource(this);

    public IInputController InputController => new WindowsInputController(this);

    internal WindowsDesktopWorker Worker => _worker;

    /// <summary>
    /// The primary-monitor bounds of the last successful capture, or null before one or after a failed attempt.
    /// Read-only metadata for diagnostics; it does not prove monitor identity.
    /// </summary>
    public WindowsMonitorBounds? LastCapturedBounds =>
        Snapshot is { } rect ? new WindowsMonitorBounds(rect.Left, rect.Top, (int)rect.Width, (int)rect.Height) : null;

    internal MonitorRect? Snapshot
    {
        get
        {
            lock (_snapshotLock)
            {
                return _snapshot;
            }
        }
    }

    public static WindowsDesktopSession Create()
    {
        if (OperatingSystem.IsWindows())
        {
            if (!IsSupportedPlatform(true, RuntimeInformation.ProcessArchitecture))
            {
                throw new WindowsDesktopException(WindowsDesktopFailure.UnsupportedPlatform, "the Windows desktop adapter supports x64 processes only");
            }

            return new WindowsDesktopSession(new Win32DesktopNative());
        }

        throw new WindowsDesktopException(WindowsDesktopFailure.UnsupportedPlatform, "the Windows desktop adapter runs on Windows only");
    }

    internal static bool IsSupportedPlatform(bool isWindows, Architecture architecture) =>
        isWindows && architecture == Architecture.X64;

    public void Dispose() => _worker.Dispose();

    internal async ValueTask<Frame> CaptureAsync(CancellationToken cancellationToken) =>
        await _worker.RunAsync(
            WorkKind.Capture,
            native => WindowsDesktopCapture.Capture(native, cancellationToken, () => SetSnapshot(null), rect => SetSnapshot(rect)),
            cancellationToken).ConfigureAwait(false);

    internal async ValueTask ClickAsync(MatchPoint point, CancellationToken cancellationToken) =>
        await _worker.RunAsync(
            WorkKind.Click,
            native =>
            {
                WindowsDesktopInput.Click(native, point, cancellationToken, () => Snapshot);
                return true;
            },
            cancellationToken).ConfigureAwait(false);

    private void SetSnapshot(MonitorRect? rect)
    {
        lock (_snapshotLock)
        {
            _snapshot = rect;
        }
    }
}
