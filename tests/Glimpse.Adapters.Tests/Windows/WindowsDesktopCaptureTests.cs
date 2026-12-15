using Glimpse.Adapters.Windows;
using Glimpse.Core.Running;

namespace Glimpse.Adapters.Tests.Windows;

public class WindowsDesktopCaptureTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static readonly string[] Query = ["EnumMonitors", "GetMonitorInfo", "GetMonitorInfo"];

    private static string[] AfterQuery(params string[] calls) => [.. Query, .. calls];

    [Fact]
    public async Task Capture_converts_top_down_bgrx_to_packed_bgr_and_ignores_the_unused_byte()
    {
        var native = new FakeWindowsDesktopNative();
        native.SetPrimary(10, 20, 13, 22);
        native.SourcePixels =
        [
            1, 2, 3, 255, 4, 5, 6, 0, 7, 8, 9, 77,
            11, 12, 13, 1, 14, 15, 16, 2, 17, 18, 19, 3,
        ];
        using var session = new WindowsDesktopSession(native);

        Frame frame = await session.CaptureSource.CaptureAsync(CancellationToken.None);

        Assert.Equal((3, 2, FramePixelFormat.Bgr24, 9), (frame.Width, frame.Height, frame.Format, frame.StrideBytes));
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 11, 12, 13, 14, 15, 16, 17, 18, 19 }, frame.Pixels.ToArray());
        Assert.Equal(new MonitorRect(10, 20, 13, 22), session.Snapshot);
    }

    [Fact]
    public async Task Capture_uses_a_top_down_32_bit_dib_the_primary_origin_and_captureblt()
    {
        var native = new FakeWindowsDesktopNative();
        using var session = new WindowsDesktopSession(native);

        await session.CaptureSource.CaptureAsync(CancellationToken.None);

        BitmapInfoHeader header = Assert.Single(native.Headers);
        Assert.Equal((40u, 8, -4, (ushort)1, (ushort)32, 0u), (header.Size, header.Width, header.Height, header.Planes, header.BitCount, header.Compression));
        Assert.Equal((10, 20, 8, 4, 0x40CC0020u), Assert.Single(native.Blits));
        Assert.All(native.MonitorInfoSizes, size => Assert.Equal(40u, size));
        Assert.Equal(2, native.MonitorInfoSizes.Count);
    }

    [Fact]
    public async Task Successful_capture_calls_native_apis_and_cleans_up_in_order_on_the_worker_thread()
    {
        var native = new FakeWindowsDesktopNative();
        using var session = new WindowsDesktopSession(native);

        await session.CaptureSource.CaptureAsync(CancellationToken.None);

        Assert.Equal(
            AfterQuery("GetScreenDc", "CreateCompatibleDc", "CreateDibSection", "SelectObject", "BitBlt", "GdiFlush", "CopyBits", "SelectObject", "DeleteDc", "DeleteObject", "ReleaseScreenDc"),
            native.CallsAfterStartup);
        Assert.Equal(session.Worker.ThreadId, Assert.Single(native.ThreadIds));
        Assert.NotEqual(Environment.CurrentManagedThreadId, session.Worker.ThreadId);
    }

    [Theory]
    [InlineData(4000, 4000)]
    [InlineData(8192, 1)]
    [InlineData(1, 8192)]
    public void Limits_accept_the_boundary(int width, int height)
    {
        WindowsCaptureLimits.Layout layout = WindowsCaptureLimits.Validate(width, height);

        Assert.Equal(width * 4, layout.SourceStride);
        Assert.Equal(width * 3, layout.OutputStride);
        Assert.Equal(checked(width * 4 * height), layout.SourceBytes);
        Assert.Equal(checked(width * 3 * height), layout.OutputBytes);
    }

    [Theory]
    [InlineData(4097, 4096)]
    [InlineData(8193, 1)]
    [InlineData(1, 8193)]
    [InlineData(long.MaxValue, 2)]
    public void Limits_reject_over_the_boundary(long width, long height)
    {
        var e = Assert.Throws<WindowsDesktopException>(() => WindowsCaptureLimits.Validate(width, height));

        Assert.Equal(WindowsDesktopFailure.CaptureTooLarge, e.Failure);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(5, 0)]
    [InlineData(-3, 5)]
    public void Limits_reject_non_positive_sizes(long width, long height)
    {
        var e = Assert.Throws<WindowsDesktopException>(() => WindowsCaptureLimits.Validate(width, height));

        Assert.Equal(WindowsDesktopFailure.InvalidMonitorBounds, e.Failure);
    }

    [Fact]
    public async Task Oversized_monitor_fails_before_any_gdi_allocation()
    {
        var native = new FakeWindowsDesktopNative();
        native.SetPrimary(0, 0, 8193, 1);
        using var session = new WindowsDesktopSession(native);

        var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await session.CaptureSource.CaptureAsync(CancellationToken.None));

        Assert.Equal(WindowsDesktopFailure.CaptureTooLarge, e.Failure);
        Assert.Equal(0, native.Count("GetScreenDc"));
        Assert.Null(session.Snapshot);
    }

    [Fact]
    public async Task Capture_converts_a_wide_row_without_padding_artifacts()
    {
        var native = new FakeWindowsDesktopNative();
        native.SetPrimary(0, 0, 5, 3);
        using var session = new WindowsDesktopSession(native);

        Frame frame = await session.CaptureSource.CaptureAsync(CancellationToken.None);

        byte[] pixels = frame.Pixels.ToArray();
        for (int y = 0; y < 3; y++)
        {
            for (int x = 0; x < 5; x++)
            {
                int src = (y * 5 + x) * 4;
                int dst = (y * 5 + x) * 3;
                Assert.Equal([(byte)(src % 251), (byte)((src + 1) % 251), (byte)((src + 2) % 251)], pixels[dst..(dst + 3)]);
            }
        }
    }

    private static readonly Dictionary<string, (Action<FakeWindowsDesktopNative> Arrange, WindowsDesktopFailure Expected)> MonitorFailureCases = new()
    {
        ["enumeration fails"] = (n => n.Script("EnumMonitors", 0, 1400), WindowsDesktopFailure.MonitorEnumerationFailed),
        ["GetMonitorInfo fails"] = (n => n.Script("GetMonitorInfo", 0, 5), WindowsDesktopFailure.MonitorInfoFailed),
        ["callback throws"] = (n => n.ThrowAlways("GetMonitorInfo", new InvalidOperationException("boom")), WindowsDesktopFailure.MonitorCallbackFailed),
        ["enumeration throws"] = (n => n.ThrowAlways("EnumMonitors", new InvalidOperationException("boom")), WindowsDesktopFailure.MonitorCallbackFailed),
        ["no primary"] = (n => n.Monitors.RemoveAt(0), WindowsDesktopFailure.PrimaryMonitorMissing),
        ["two primaries"] = (n => n.Monitors[1] = (2, n.Monitors[1].Rect, true), WindowsDesktopFailure.PrimaryMonitorAmbiguous),
        ["empty bounds"] = (n => n.SetPrimary(5, 5, 5, 9), WindowsDesktopFailure.InvalidMonitorBounds),
        ["inverted bounds"] = (n => n.SetPrimary(9, 5, 5, 9), WindowsDesktopFailure.InvalidMonitorBounds),
    };

    public static TheoryData<string> MonitorFailures => new(MonitorFailureCases.Keys);

    [Theory]
    [MemberData(nameof(MonitorFailures))]
    public async Task Monitor_query_failures_are_typed_and_leave_no_snapshot(string name)
    {
        (Action<FakeWindowsDesktopNative> arrange, WindowsDesktopFailure expected) = MonitorFailureCases[name];
        var native = new FakeWindowsDesktopNative();
        arrange(native);
        using var session = new WindowsDesktopSession(native);

        var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await session.CaptureSource.CaptureAsync(CancellationToken.None));

        Assert.Equal(expected, e.Failure);
        Assert.Equal(0, native.Count("GetScreenDc"));
        Assert.Null(session.Snapshot);
    }

    [Fact]
    public async Task Monitor_info_failure_keeps_the_native_error_code_and_stops_enumeration()
    {
        var native = new FakeWindowsDesktopNative();
        native.Script("GetMonitorInfo", 0, 1461);
        using var session = new WindowsDesktopSession(native);

        var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await session.CaptureSource.CaptureAsync(CancellationToken.None));

        Assert.Equal(1461, e.NativeError);
        Assert.Equal(1, native.Count("GetMonitorInfo"));
    }

    private static readonly Dictionary<string, (Action<FakeWindowsDesktopNative> Arrange, string[] Calls)> AcquisitionCases = new()
    {
        ["GetDC null"] = (n => n.Script("GetScreenDc", 0, 5), AfterQuery("GetScreenDc")),
        ["CreateCompatibleDC null"] = (n => n.Script("CreateCompatibleDc", 0, 6), AfterQuery("GetScreenDc", "CreateCompatibleDc", "ReleaseScreenDc")),
        ["CreateDIBSection null"] = (n => n.Script("CreateDibSection", 0, 7), AfterQuery("GetScreenDc", "CreateCompatibleDc", "CreateDibSection", "DeleteDc", "ReleaseScreenDc")),
        ["null bits"] = (n => n.Bits = 0, AfterQuery("GetScreenDc", "CreateCompatibleDc", "CreateDibSection", "DeleteDc", "DeleteObject", "ReleaseScreenDc")),
        ["SelectObject NULL"] = (n => n.Script("SelectObject", 0, 8), AfterQuery("GetScreenDc", "CreateCompatibleDc", "CreateDibSection", "SelectObject", "DeleteDc", "DeleteObject", "ReleaseScreenDc")),
        ["SelectObject HGDI_ERROR"] = (n => n.Script("SelectObject", -1, 9), AfterQuery("GetScreenDc", "CreateCompatibleDc", "CreateDibSection", "SelectObject", "DeleteDc", "DeleteObject", "ReleaseScreenDc")),
        ["BitBlt fails"] = (n => n.Script("BitBlt", 0, 10), AfterQuery("GetScreenDc", "CreateCompatibleDc", "CreateDibSection", "SelectObject", "BitBlt", "SelectObject", "DeleteDc", "DeleteObject", "ReleaseScreenDc")),
        ["GdiFlush fails"] = (n => n.Script("GdiFlush", 0, 11), AfterQuery("GetScreenDc", "CreateCompatibleDc", "CreateDibSection", "SelectObject", "BitBlt", "GdiFlush", "SelectObject", "DeleteDc", "DeleteObject", "ReleaseScreenDc")),
    };

    public static TheoryData<string> AcquisitionFailures => new(AcquisitionCases.Keys);

    [Theory]
    [MemberData(nameof(AcquisitionFailures))]
    public async Task Acquisition_failures_clean_up_exactly_what_was_acquired_and_keep_the_session_usable(string name)
    {
        (Action<FakeWindowsDesktopNative> arrange, string[] expectedCalls) = AcquisitionCases[name];
        var native = new FakeWindowsDesktopNative();
        arrange(native);
        using var session = new WindowsDesktopSession(native);

        var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await session.CaptureSource.CaptureAsync(CancellationToken.None));

        Assert.Equal(WindowsDesktopFailure.CaptureFailed, e.Failure);
        Assert.Empty(e.CleanupErrors);
        Assert.Equal(expectedCalls, native.CallsAfterStartup);
        Assert.Equal(0, native.Count("CopyBits"));
        Assert.Null(session.Snapshot);

        native.Script("GetScreenDc", 0x100);
        native.Script("CreateCompatibleDc", 0x200);
        native.Script("CreateDibSection", 0x300);
        native.Script("SelectObject", 0x400);
        native.Script("BitBlt", 1);
        native.Script("GdiFlush", 1);
        native.Bits = 0x1000;
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        Assert.NotNull(session.Snapshot);
    }

    [Fact]
    public async Task Acquisition_failure_reports_the_native_error_code()
    {
        var native = new FakeWindowsDesktopNative();
        native.Script("BitBlt", 0, 1234);
        using var session = new WindowsDesktopSession(native);

        var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await session.CaptureSource.CaptureAsync(CancellationToken.None));

        Assert.Equal(1234, e.NativeError);
    }

    public static TheoryData<string, string> CleanupSteps => new()
    {
        { "restore", "SelectObject" },
        { "DeleteDC", "DeleteDc" },
        { "DeleteObject", "DeleteObject" },
        { "ReleaseDC", "ReleaseScreenDc" },
    };

    [Theory]
    [MemberData(nameof(CleanupSteps))]
    public async Task Cleanup_failure_discards_the_frame_and_faults_the_session(string _, string failingCall)
    {
        var native = new FakeWindowsDesktopNative();
        if (failingCall == "SelectObject")
        {
            native.ScriptOnce("SelectObject", 0x400);
            native.ScriptOnce("SelectObject", 0, 77);
        }
        else
        {
            native.Script(failingCall, 0, 77);
        }

        using var session = new WindowsDesktopSession(native);

        var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await session.CaptureSource.CaptureAsync(CancellationToken.None));

        Assert.Equal(WindowsDesktopFailure.CleanupFailed, e.Failure);
        Assert.Equal(WindowsDesktopFaultScope.Session, e.FaultScope);
        WindowsDesktopException cleanup = Assert.IsType<WindowsDesktopException>(Assert.Single(e.CleanupErrors));
        Assert.Equal(77, cleanup.NativeError);
        Assert.Equal(
            AfterQuery("GetScreenDc", "CreateCompatibleDc", "CreateDibSection", "SelectObject", "BitBlt", "GdiFlush", "CopyBits", "SelectObject", "DeleteDc", "DeleteObject", "ReleaseScreenDc"),
            native.CallsAfterStartup);
        Assert.Null(session.Snapshot);

        var later = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await session.CaptureSource.CaptureAsync(CancellationToken.None));
        Assert.Equal(WindowsDesktopFailure.SessionFaulted, later.Failure);
    }

    [Theory]
    [MemberData(nameof(CleanupSteps))]
    public async Task Cleanup_exceptions_are_recorded_and_remaining_cleanup_still_runs(string _, string failingCall)
    {
        var native = new FakeWindowsDesktopNative();
        if (failingCall == "SelectObject")
        {
            native.ThrowOnCall("SelectObject", 2, new InvalidOperationException("cleanup boom"));
        }
        else
        {
            native.ThrowAlways(failingCall, new InvalidOperationException("cleanup boom"));
        }

        using var session = new WindowsDesktopSession(native);

        var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await session.CaptureSource.CaptureAsync(CancellationToken.None));

        Assert.Equal(WindowsDesktopFailure.CleanupFailed, e.Failure);
        Assert.IsType<InvalidOperationException>(Assert.Single(e.CleanupErrors).InnerException);
        Assert.Equal("ReleaseScreenDc", native.CallsAfterStartup[^1]);
    }

    [Fact]
    public async Task Cleanup_failures_are_attached_in_order_without_masking_the_primary_error()
    {
        var native = new FakeWindowsDesktopNative();
        native.Script("BitBlt", 0, 10);
        native.Script("DeleteDc", 0, 21);
        native.Script("ReleaseScreenDc", 0, 22);
        using var session = new WindowsDesktopSession(native);

        var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await session.CaptureSource.CaptureAsync(CancellationToken.None));

        Assert.Equal(WindowsDesktopFailure.CaptureFailed, e.Failure);
        Assert.Equal(10, e.NativeError);
        Assert.Equal([21, 22], e.CleanupErrors.Cast<WindowsDesktopException>().Select(c => c.NativeError));
        Assert.Equal(WindowsDesktopFaultScope.Session, e.FaultScope);
    }

    [Fact]
    public async Task Failed_restore_still_deletes_the_dc_before_the_bitmap()
    {
        var native = new FakeWindowsDesktopNative();
        native.Script("GdiFlush", 0, 3);
        native.ScriptOnce("SelectObject", 0x400);
        native.ScriptOnce("SelectObject", 0, 4);
        using var session = new WindowsDesktopSession(native);

        var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await session.CaptureSource.CaptureAsync(CancellationToken.None));

        Assert.Equal(["SelectObject", "DeleteDc", "DeleteObject", "ReleaseScreenDc"], native.CallsAfterStartup.TakeLast(4));
        Assert.Single(e.CleanupErrors);
    }

    [Fact]
    public async Task Native_exception_during_capture_is_the_primary_error_and_does_not_fault_the_session()
    {
        var native = new FakeWindowsDesktopNative();
        native.ThrowOnCall("BitBlt", 1, new InvalidOperationException("blit exploded"));
        using var session = new WindowsDesktopSession(native);

        var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await session.CaptureSource.CaptureAsync(CancellationToken.None));

        Assert.Equal(WindowsDesktopFailure.CaptureFailed, e.Failure);
        Assert.IsType<InvalidOperationException>(e.InnerException);
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_failed_attempt_invalidates_the_previous_snapshot()
    {
        var native = new FakeWindowsDesktopNative();
        using var session = new WindowsDesktopSession(native);
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        Assert.NotNull(session.Snapshot);
        native.ScriptOnce("GdiFlush", 0, 1);

        await Assert.ThrowsAsync<WindowsDesktopException>(async () => await session.CaptureSource.CaptureAsync(CancellationToken.None));

        Assert.Null(session.Snapshot);
    }

    [Fact]
    public async Task A_pre_cancelled_capture_does_no_native_work_and_keeps_the_snapshot()
    {
        var native = new FakeWindowsDesktopNative();
        using var session = new WindowsDesktopSession(native);
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        MonitorRect? before = session.Snapshot;
        int calls = native.Calls.Count;
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await session.CaptureSource.CaptureAsync(cts.Token));

        Assert.Equal(before, session.Snapshot);
        Assert.Equal(calls, native.Calls.Count);
    }

    [Fact]
    public async Task Cancellation_between_dequeue_and_the_operation_keeps_the_snapshot()
    {
        var native = new FakeWindowsDesktopNative();
        using var session = new WindowsDesktopSession(native);
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        MonitorRect? before = session.Snapshot;
        int calls = native.Calls.Count;
        using var cts = new CancellationTokenSource();
        session.Worker.AfterDequeue = _ => cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await session.CaptureSource.CaptureAsync(cts.Token));

        Assert.Equal(before, session.Snapshot);
        Assert.Equal(calls, native.Calls.Count);
    }

    [Fact]
    public async Task Cancellation_before_publish_discards_the_frame_and_leaves_no_snapshot()
    {
        var native = new FakeWindowsDesktopNative();
        using var session = new WindowsDesktopSession(native);
        using var cts = new CancellationTokenSource();
        native.Hook("ReleaseScreenDc", () => cts.Cancel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await session.CaptureSource.CaptureAsync(cts.Token));

        Assert.Null(session.Snapshot);
        Assert.Equal("ReleaseScreenDc", native.CallsAfterStartup[^1]);
    }

    [Fact]
    public async Task Cancelling_a_queued_capture_never_reaches_native_code()
    {
        var native = new FakeWindowsDesktopNative();
        using var session = new WindowsDesktopSession(native);
        FakeWindowsDesktopNative.Gate gate = native.GateOn("GetScreenDc");
        ValueTask<Frame> first = session.CaptureSource.CaptureAsync(CancellationToken.None);
        gate.WaitEntered();
        using var cts = new CancellationTokenSource();
        ValueTask<Frame> queued = session.CaptureSource.CaptureAsync(cts.Token);
        Assert.Equal(1, session.Worker.ActiveRegistrations);

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await queued.AsTask().WaitAsync(Timeout));
        Assert.Equal(0, session.Worker.ActiveRegistrations);
        gate.Release.Set();
        await first.AsTask().WaitAsync(Timeout);

        Assert.Equal(1, native.Count("EnumMonitors"));
    }
}
