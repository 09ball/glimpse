using Glimpse.Adapters.Windows;

namespace Glimpse.Adapters.Tests.Windows;

public class WindowsCapturedBoundsTests
{
    [Fact]
    public async Task Bounds_are_null_before_a_capture_and_match_the_primary_monitor_after_one()
    {
        var native = new FakeWindowsDesktopNative();
        native.SetPrimary(10, 20, 13, 22);
        using var session = new WindowsDesktopSession(native);

        Assert.Null(session.LastCapturedBounds);

        await session.CaptureSource.CaptureAsync(CancellationToken.None);

        Assert.Equal(new WindowsMonitorBounds(10, 20, 3, 2), session.LastCapturedBounds);
    }
}
