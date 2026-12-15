using Glimpse.Adapters.Windows;
using Glimpse.Core.Running;

namespace Glimpse.Adapters.Tests.Windows;

public class WindowsDesktopInputTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static async Task<(FakeWindowsDesktopNative Native, WindowsDesktopSession Session)> Captured()
    {
        var native = new FakeWindowsDesktopNative();
        var session = new WindowsDesktopSession(native);
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        return (native, session);
    }

    private static ValueTask Click(WindowsDesktopSession session, int x, int y, CancellationToken token = default) =>
        session.InputController.ClickAsync(new MatchPoint(x, y), token);

    [Fact]
    public async Task Click_before_any_capture_fails_without_touching_the_cursor()
    {
        var native = new FakeWindowsDesktopNative();
        using var session = new WindowsDesktopSession(native);

        var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await Click(session, 0, 0));

        Assert.Equal(WindowsDesktopFailure.NoCapturedFrame, e.Failure);
        Assert.Empty(native.CallsAfterStartup);
    }

    [Fact]
    public async Task Click_maps_the_point_to_physical_coordinates_and_sends_one_down_up_pair()
    {
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            await Click(session, 2, 1);

            Assert.Equal(["EnumMonitors", "GetMonitorInfo", "GetMonitorInfo", "SetCursorPos", "GetCursorPos", "SendInput"], native.CallsAfterStartup.TakeLast(6));
            InputRecord[] sent = Assert.Single(native.Inputs);
            Assert.Equal(2, sent.Length);
            Assert.Equal([0x0002u, 0x0004u], sent.Select(i => i.Mouse.Flags));
            Assert.All(sent, i =>
            {
                Assert.Equal(0u, i.Type);
                Assert.Equal((0, 0, 0u, 0u, (nuint)0), (i.Mouse.Dx, i.Mouse.Dy, i.Mouse.MouseData, i.Mouse.Time, i.Mouse.ExtraInfo));
            });
            Assert.Equal(40, Assert.Single(native.InputSizes));
            Assert.Equal(1, native.Count("SetCursorPos"));
        }
    }

    [Fact]
    public async Task Click_targets_left_plus_x_and_top_plus_y_exactly()
    {
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            native.Hook("GetCursorPos", () => { });
            await Click(session, 7, 3);

            Assert.Equal(new NativePoint { X = 17, Y = 23 }, native.CursorReadBack ?? new NativePoint { X = 17, Y = 23 });
            native.CursorReadBack = new NativePoint { X = 18, Y = 23 };
            var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await Click(session, 7, 3));
            Assert.Equal(WindowsDesktopFailure.CursorVerificationFailed, e.Failure);
        }
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    [InlineData(8, 0)]
    [InlineData(0, 4)]
    [InlineData(int.MaxValue, int.MaxValue)]
    [InlineData(int.MinValue, 0)]
    public async Task Points_outside_the_captured_monitor_are_rejected_not_clamped(int x, int y)
    {
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await Click(session, x, y));

            Assert.Equal(WindowsDesktopFailure.InvalidCoordinates, e.Failure);
            Assert.Equal(0, native.Count("SetCursorPos"));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Any_changed_edge_of_the_primary_monitor_is_stale_geometry(int edge)
    {
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            int[] bounds = [10, 20, 18, 24];
            bounds[edge] += 1;
            native.SetPrimary(bounds[0], bounds[1], bounds[2], bounds[3]);

            var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await Click(session, 1, 1));

            Assert.Equal(WindowsDesktopFailure.StaleGeometry, e.Failure);
            Assert.Equal(0, native.Count("SetCursorPos"));
        }
    }

    [Fact]
    public async Task A_requery_failure_blocks_the_click()
    {
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            native.Monitors.RemoveAt(0);

            var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await Click(session, 1, 1));

            Assert.Equal(WindowsDesktopFailure.PrimaryMonitorMissing, e.Failure);
            Assert.Equal(0, native.Count("SetCursorPos"));
        }
    }

    [Fact]
    public async Task Cursor_move_failure_sends_no_input_and_leaves_input_usable()
    {
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            native.ScriptOnce("SetCursorPos", 0, 5);

            var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await Click(session, 1, 1));

            Assert.Equal((WindowsDesktopFailure.CursorMoveFailed, 5), (e.Failure, e.NativeError));
            Assert.Empty(native.Inputs);
            await Click(session, 1, 1);
            Assert.Single(native.Inputs);
        }
    }

    [Fact]
    public async Task Cursor_read_failure_sends_no_input()
    {
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            native.ScriptOnce("GetCursorPos", 0, 6);

            var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await Click(session, 1, 1));

            Assert.Equal(WindowsDesktopFailure.CursorVerificationFailed, e.Failure);
            Assert.Empty(native.Inputs);
        }
    }

    [Fact]
    public async Task Cursor_mismatch_sends_no_input()
    {
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            native.CursorReadBack = new NativePoint { X = 0, Y = 0 };

            var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await Click(session, 1, 1));

            Assert.Equal(WindowsDesktopFailure.CursorVerificationFailed, e.Failure);
            Assert.Empty(native.Inputs);
        }
    }

    [Fact]
    public async Task Rejected_input_is_not_retried_and_input_stays_usable()
    {
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            native.ScriptOnce("SendInput", 0, 5);

            var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await Click(session, 1, 1));

            Assert.Equal((WindowsDesktopFailure.InputRejected, 5), (e.Failure, e.NativeError));
            Assert.Single(native.Inputs);
            await Click(session, 1, 1);
            Assert.Equal(2, native.Inputs.Count);
        }
    }

    [Theory]
    [InlineData(1u, WindowsDesktopFailure.InputPartiallyDelivered)]
    [InlineData(3u, WindowsDesktopFailure.InputDeliveryUncertain)]
    [InlineData(uint.MaxValue, WindowsDesktopFailure.InputDeliveryUncertain)]
    public async Task Unclean_dispatch_sends_exactly_one_confirmed_left_up_and_input_stays_usable(uint result, WindowsDesktopFailure expected)
    {
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            native.ScriptOnce("SendInput", result);
            native.ScriptOnce("SendInput", 1);

            var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await Click(session, 1, 1));

            Assert.Equal(expected, e.Failure);
            Assert.Equal(WindowsDesktopFaultScope.None, e.FaultScope);
            Assert.Equal(2, native.Inputs.Count);
            Assert.Equal(2, native.Inputs[0].Length);
            InputRecord release = Assert.Single(native.Inputs[1]);
            Assert.Equal(0x0004u, release.Mouse.Flags);
            await Click(session, 1, 1);
            Assert.Equal(3, native.Inputs.Count);
        }
    }

    [Fact]
    public async Task A_throw_from_the_first_send_is_uncertain_and_releases_once()
    {
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            native.ThrowOnCall("SendInput", 1, new InvalidOperationException("send exploded"));

            var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await Click(session, 1, 1));

            Assert.Equal(WindowsDesktopFailure.InputDeliveryUncertain, e.Failure);
            Assert.IsType<InvalidOperationException>(e.InnerException);
            Assert.Equal(2, native.Inputs.Count);
        }
    }

    private static readonly Dictionary<string, Action<FakeWindowsDesktopNative>> UnconfirmedCases = new()
    {
        ["partial then release returns 0"] = n => { n.ScriptOnce("SendInput", 1); n.ScriptOnce("SendInput", 0, 5); },
        ["partial then release returns 2"] = n => { n.ScriptOnce("SendInput", 1); n.ScriptOnce("SendInput", 2); },
        ["partial then release throws"] = n => { n.ScriptOnce("SendInput", 1); n.ThrowOnCall("SendInput", 2, new InvalidOperationException("release")); },
        ["excess then release returns 0"] = n => { n.ScriptOnce("SendInput", 3); n.ScriptOnce("SendInput", 0); },
        ["throw then release returns 0"] = n => { n.ThrowOnCall("SendInput", 1, new InvalidOperationException("x")); n.ScriptOnce("SendInput", 0); },
    };

    public static TheoryData<string> UnconfirmedReleases => new(UnconfirmedCases.Keys);

    [Theory]
    [MemberData(nameof(UnconfirmedReleases))]
    public async Task An_unconfirmed_release_faults_input_but_not_capture(string name)
    {
        Action<FakeWindowsDesktopNative> arrange = UnconfirmedCases[name];
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            arrange(native);

            var e = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await Click(session, 1, 1));

            Assert.Equal(WindowsDesktopFailure.InputFaulted, e.Failure);
            Assert.Equal(WindowsDesktopFaultScope.Input, e.FaultScope);
            int sends = native.Inputs.Count;
            int cursorCalls = native.Count("SetCursorPos");

            var later = await Assert.ThrowsAsync<WindowsDesktopException>(async () => await Click(session, 1, 1));

            Assert.Equal(WindowsDesktopFailure.InputFaulted, later.Failure);
            Assert.Equal(sends, native.Inputs.Count);
            Assert.Equal(cursorCalls, native.Count("SetCursorPos"));
            await session.CaptureSource.CaptureAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Queued_clicks_fail_without_native_work_when_input_faults_but_queued_captures_still_run_in_order()
    {
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            native.ScriptOnce("SendInput", 1);
            native.ScriptOnce("SendInput", 0);
            FakeWindowsDesktopNative.Gate gate = native.GateOn("SendInput");
            ValueTask active = Click(session, 1, 1);
            gate.WaitEntered();
            ValueTask queuedClick = Click(session, 2, 2);
            ValueTask<Frame> queuedCapture = session.CaptureSource.CaptureAsync(CancellationToken.None);
            ValueTask queuedClick2 = Click(session, 3, 3);
            int cursorCalls = native.Count("SetCursorPos");

            gate.Release.Set();

            Assert.Equal(WindowsDesktopFailure.InputFaulted, (await Assert.ThrowsAsync<WindowsDesktopException>(async () => await active.AsTask().WaitAsync(Timeout))).Failure);
            Assert.Equal(WindowsDesktopFailure.InputFaulted, (await Assert.ThrowsAsync<WindowsDesktopException>(async () => await queuedClick.AsTask().WaitAsync(Timeout))).Failure);
            Assert.Equal(WindowsDesktopFailure.InputFaulted, (await Assert.ThrowsAsync<WindowsDesktopException>(async () => await queuedClick2.AsTask().WaitAsync(Timeout))).Failure);
            await queuedCapture.AsTask().WaitAsync(Timeout);
            Assert.Equal(cursorCalls, native.Count("SetCursorPos"));
            Assert.Equal(2, native.Inputs.Count);
            Assert.Equal(0, session.Worker.ActiveRegistrations);
        }
    }

    [Fact]
    public async Task Cancellation_between_dequeue_and_the_click_starts_does_not_move_the_cursor()
    {
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            MonitorRect? snapshot = session.Snapshot;
            using var cts = new CancellationTokenSource();
            session.Worker.AfterDequeue = _ => cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await Click(session, 1, 1, cts.Token));

            Assert.Equal(0, native.Count("SetCursorPos"));
            Assert.Equal(snapshot, session.Snapshot);
        }
    }

    [Fact]
    public async Task Cancellation_after_the_cursor_check_stops_before_send_input()
    {
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            using var cts = new CancellationTokenSource();
            native.Hook("GetCursorPos", () => cts.Cancel());

            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await Click(session, 1, 1, cts.Token));

            Assert.Equal(1, native.Count("SetCursorPos"));
            Assert.Empty(native.Inputs);
            await Click(session, 1, 1);
        }
    }

    [Fact]
    public async Task Cancellation_once_the_buttons_are_dispatching_does_not_interrupt_the_click()
    {
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            using var cts = new CancellationTokenSource();
            native.Hook("SendInput", () => cts.Cancel());

            await Click(session, 1, 1, cts.Token);

            Assert.Single(native.Inputs);
        }
    }

    [Fact]
    public async Task Cancelling_a_queued_click_removes_it_before_any_native_work()
    {
        (FakeWindowsDesktopNative native, WindowsDesktopSession session) = await Captured();
        using (session)
        {
            FakeWindowsDesktopNative.Gate gate = native.GateOn("SetCursorPos");
            ValueTask active = Click(session, 1, 1);
            gate.WaitEntered();
            using var cts = new CancellationTokenSource();
            ValueTask queued = Click(session, 2, 2, cts.Token);

            await cts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await queued.AsTask().WaitAsync(Timeout));
            gate.Release.Set();
            await active.AsTask().WaitAsync(Timeout);

            Assert.Equal(1, native.Count("SetCursorPos"));
            Assert.Single(native.Inputs);
        }
    }
}
