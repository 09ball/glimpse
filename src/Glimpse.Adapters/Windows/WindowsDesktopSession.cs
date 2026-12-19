using System.Runtime.InteropServices;
using Glimpse.Core.Running;

namespace Glimpse.Adapters.Windows;

// Captured bounds do not prove monitor identity, and a started native call cannot be cancelled. One snapshot is shared,
// so concurrent flows cannot tell which frame a click belongs to.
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
