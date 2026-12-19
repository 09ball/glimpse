using System.Text.RegularExpressions;
using Glimpse.Adapters.Windows;
using Glimpse.Core.Flows;
using Glimpse.Core.Running;

namespace Glimpse.Adapters.Tests.Windows;

public sealed class WindowsAbortHotkeyTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Ready = TimeSpan.FromSeconds(5);

    private static AbortHotkeyRegistration Register(CancellationTokenSource abort, FakeWindowsHotkeyNative fake, TimeSpan? ready = null) =>
        WindowsAbortHotkey.TryRegister(abort, isWindows: true, () => fake, ready ?? Ready);

    private static void WaitUntil(Func<bool> condition)
    {
        Assert.True(SpinWait.SpinUntil(condition, Bound), "condition not reached in time");
    }

    [Fact]
    public void Unsupported_platform_returns_unsupported_without_native_calls()
    {
        using var abort = new CancellationTokenSource();

        AbortHotkeyRegistration result = WindowsAbortHotkey.TryRegister(
            abort, isWindows: false, () => throw new InvalidOperationException("native layer must not be created"), Ready);

        Assert.Equal(AbortHotkeyStatus.Unsupported, result.Status);
        Assert.Null(result.Hotkey);
        Assert.NotNull(result.Error);
        Assert.False(abort.IsCancellationRequested);
    }

    [Fact]
    public void Registers_ctrl_alt_f12_without_repeat_on_the_listener_thread()
    {
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative();

        AbortHotkeyRegistration result = Register(abort, fake);

        Assert.Equal(AbortHotkeyStatus.Registered, result.Status);
        Assert.NotNull(result.Hotkey);
        Assert.Null(result.Error);
        Assert.True(result.Hotkey.IsListening);
        Assert.Equal((1, 0x2u | 0x1u | 0x4000u, 0x7Bu), fake.Registered);
        Assert.Equal("Glimpse.AbortHotkey", fake.ListenerName);
        Assert.NotSame(Thread.CurrentThread, fake.RegisterThread);
        Assert.Same(fake.RegisterThread, fake.QueueThread);
        Assert.Equal(250u, fake.TimerInterval);
        Assert.True(fake.TimerActive);
        Assert.Same(fake.RegisterThread, fake.TimerStartThread);
        result.Hotkey.Dispose();
    }

    [Fact]
    public void Failed_registration_returns_failed_with_win32_error_and_no_listener()
    {
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative { RegisterResult = false, RegisterError = 1409 };

        AbortHotkeyRegistration result = Register(abort, fake);

        Assert.Equal(AbortHotkeyStatus.Failed, result.Status);
        Assert.Null(result.Hotkey);
        Assert.Equal(1409, result.Win32Error);
        Assert.Contains("Ctrl+Alt+F12", result.Error);
        Assert.True(fake.RegisterThread!.Join(Bound));
        Assert.Equal(0, fake.UnregisterCount);
        Assert.False(abort.IsCancellationRequested);
    }

    [Fact]
    public void Late_registration_after_timeout_is_unregistered_and_the_thread_exits()
    {
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative { RegisterGate = new ManualResetEventSlim() };

        AbortHotkeyRegistration result = Register(abort, fake, TimeSpan.FromMilliseconds(50));

        Assert.Equal(AbortHotkeyStatus.Failed, result.Status);
        Assert.Null(result.Hotkey);
        fake.RegisterGate.Set();
        Assert.True(fake.Unregistered.Wait(Bound));
        Assert.True(fake.RegisterThread!.Join(Bound));
        Assert.Equal(1, fake.UnregisterCount);
        Assert.False(abort.IsCancellationRequested);
    }

    [Fact]
    public void Hotkey_message_cancels_the_token_source_and_nothing_else_does()
    {
        using var ignoredAbort = new CancellationTokenSource();
        var ignored = new FakeWindowsHotkeyNative();
        WindowsAbortHotkey ignoredHotkey = Register(ignoredAbort, ignored).Hotkey!;
        ignored.Press(id: 2);
        ignored.Send(0x0113, 1);

        // The initial GetMessage plus one per handled message: both have been processed while still listening.
        WaitUntil(() => ignored.GetMessageCalls >= 3);
        Assert.False(ignoredAbort.IsCancellationRequested);
        Assert.True(ignoredHotkey.IsListening);
        ignoredHotkey.Dispose();
        Assert.False(ignoredAbort.IsCancellationRequested);

        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative();
        WindowsAbortHotkey hotkey = Register(abort, fake).Hotkey!;
        fake.Press();

        Assert.True(abort.Token.WaitHandle.WaitOne(Bound));
        hotkey.Dispose();
    }

    [Fact]
    public async Task Hotkey_press_cancels_a_running_flow()
    {
        using var dir = new TempDir();
        dir.Write("target.png", Scenes.TemplatePng());
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative();
        using WindowsAbortHotkey hotkey = Register(abort, fake).Hotkey!;
        var capture = new BlockingCapture();
        var runner = new FlowRunner(capture, new NoMatchFinder(), new NoInput());
        var flow = new Flow(1, [new ImageStep("target.png", 0.9, 60_000, false, 1, 60_000)]);

        Task<FlowRunResult> run = runner.RunAsync(flow, dir.Path, abort.Token);
        Assert.True(capture.Entered.Wait(Bound));
        fake.Press();

        FlowRunResult result = await run.WaitAsync(Bound);
        Assert.Equal(FlowRunStatus.Cancelled, result.Status);
        Assert.Equal(StepOutcome.Cancelled, Assert.Single(result.Steps).Outcome);
    }

    [Fact]
    public void Dispose_unregisters_on_the_listener_thread_joins_and_is_idempotent()
    {
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative();
        WindowsAbortHotkey hotkey = Register(abort, fake).Hotkey!;

        hotkey.Dispose();
        hotkey.Dispose();

        Assert.False(hotkey.IsListening);
        Assert.Equal(1, fake.UnregisterCount);
        Assert.Equal(1, fake.PostQuitCalls);
        Assert.Same(fake.RegisterThread, fake.UnregisterThread);
        Assert.Same(fake.RegisterThread, fake.TimerStopThread);
        Assert.False(fake.TimerActive);
        Assert.False(fake.RegisterThread!.IsAlive);
        Assert.False(abort.IsCancellationRequested);
    }

    [Fact]
    public void Wake_timer_failure_returns_failed_and_releases_the_hotkey()
    {
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative { TimerResult = false, TimerError = 1455 };

        AbortHotkeyRegistration result = Register(abort, fake);

        Assert.Equal(AbortHotkeyStatus.Failed, result.Status);
        Assert.Null(result.Hotkey);
        Assert.Equal(1455, result.Win32Error);
        Assert.Contains("timer", result.Error);
        Assert.True(fake.RegisterThread!.Join(Bound));
        Assert.Equal(1, fake.UnregisterCount);
        Assert.Same(fake.RegisterThread, fake.UnregisterThread);
        Assert.False(fake.TimerActive);
        Assert.Equal(0, fake.GetMessageCalls);
        Assert.False(abort.IsCancellationRequested);
    }

    [Fact]
    public void Late_registration_after_timeout_also_stops_the_timer()
    {
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative { RegisterGate = new ManualResetEventSlim() };

        Register(abort, fake, TimeSpan.FromMilliseconds(50));
        fake.RegisterGate.Set();

        Assert.True(fake.RegisterThread!.Join(Bound));
        Assert.Equal(1, fake.UnregisterCount);
        Assert.False(fake.TimerActive);
        Assert.Same(fake.RegisterThread, fake.TimerStopThread);
    }

    [Fact]
    public void A_timer_tick_wakes_the_listener_when_every_quit_post_fails()
    {
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative { PostQuitFailures = int.MaxValue };
        WindowsAbortHotkey hotkey = Register(abort, fake).Hotkey!;

        // Windows delivers the tick once Dispose is under way; the test injects no other message.
        var ticker = new Thread(() =>
        {
            SpinWait.SpinUntil(() => fake.PostQuitCalls >= 3, Bound);
            fake.Tick();
        });
        ticker.Start();
        hotkey.Dispose();
        Assert.True(ticker.Join(Bound));

        Assert.True(fake.RegisterThread!.Join(Bound));
        Assert.True(fake.PostQuitCalls >= 3);
        Assert.Equal(0, fake.OtherMessagesSent);
        Assert.Equal(1, fake.UnregisterCount);
        Assert.Same(fake.RegisterThread, fake.UnregisterThread);
        Assert.False(fake.TimerActive);
        Assert.False(abort.IsCancellationRequested);
    }

    [Fact]
    public void Hotkey_message_handled_after_dispose_began_does_not_cancel()
    {
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative { PressBeforeQuit = true };
        WindowsAbortHotkey hotkey = Register(abort, fake).Hotkey!;

        // The press is queued by PostQuit, so the listener reads it after Dispose has set its disposed state.
        hotkey.Dispose();

        Assert.False(fake.RegisterThread!.IsAlive);
        Assert.Equal(1, fake.HotkeyMessagesDelivered);
        Assert.Equal(1, fake.UnregisterCount);
        Assert.False(abort.IsCancellationRequested);
    }

    [Fact]
    public void Dispose_retries_a_failed_quit_post_and_still_unregisters()
    {
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative { PostQuitFailures = 3 };
        WindowsAbortHotkey hotkey = Register(abort, fake).Hotkey!;

        hotkey.Dispose();

        Assert.Equal(4, fake.PostQuitCalls);
        Assert.False(fake.RegisterThread!.IsAlive);
        Assert.Equal(1, fake.UnregisterCount);
        Assert.False(abort.IsCancellationRequested);
    }

    [Fact]
    public void Dispose_gives_up_after_its_bound_and_a_later_timer_tick_still_releases_the_listener()
    {
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative { PostQuitFailures = int.MaxValue };
        WindowsAbortHotkey hotkey = Register(abort, fake).Hotkey!;

        var timer = System.Diagnostics.Stopwatch.StartNew();
        hotkey.Dispose();
        timer.Stop();

        Assert.InRange(timer.Elapsed, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(4));
        Assert.True(fake.PostQuitCalls > 1);
        Assert.False(hotkey.IsListening);
        Assert.False(abort.IsCancellationRequested);

        // The next timer tick (Windows delivers it every 250 ms) releases the key; no other message is sent.
        Assert.True(fake.Tick());
        Assert.True(fake.RegisterThread!.Join(Bound));
        Assert.Equal(0, fake.OtherMessagesSent);
        Assert.Equal(1, fake.UnregisterCount);
    }

    [Fact]
    public void Dispose_from_a_cancellation_callback_does_not_deadlock()
    {
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative();
        WindowsAbortHotkey hotkey = Register(abort, fake).Hotkey!;
        abort.Token.Register(hotkey.Dispose);

        fake.Press();

        Assert.True(fake.Unregistered.Wait(Bound));
        Assert.True(fake.RegisterThread!.Join(Bound));
        Assert.False(hotkey.IsListening);
    }

    [Fact]
    public void Dispose_from_a_cancellation_callback_exits_even_when_quit_cannot_be_posted()
    {
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative { PostQuitFailures = int.MaxValue };
        WindowsAbortHotkey hotkey = Register(abort, fake).Hotkey!;
        abort.Token.Register(hotkey.Dispose);

        fake.Press();

        Assert.True(fake.RegisterThread!.Join(Bound));
        Assert.Equal(1, fake.UnregisterCount);
        Assert.False(hotkey.IsListening);
    }

    [Fact]
    public void Throwing_cancellation_callback_does_not_stop_the_listener()
    {
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative();
        WindowsAbortHotkey hotkey = Register(abort, fake).Hotkey!;
        abort.Token.Register(() => throw new InvalidOperationException("callback failure"));

        fake.Press();

        Assert.True(abort.Token.WaitHandle.WaitOne(Bound));
        WaitUntil(() => fake.GetMessageCalls >= 2);
        Assert.True(hotkey.IsListening);
        Assert.True(fake.RegisterThread!.IsAlive);
        Assert.Equal(0, fake.UnregisterCount);
        hotkey.Dispose();
        Assert.Equal(1, fake.UnregisterCount);
    }

    [Fact]
    public void Native_factory_failure_returns_failed_without_cancelling()
    {
        using var abort = new CancellationTokenSource();

        AbortHotkeyRegistration result = WindowsAbortHotkey.TryRegister(
            abort, isWindows: true, () => throw new InvalidOperationException("no native layer"), Ready);

        Assert.Equal(AbortHotkeyStatus.Failed, result.Status);
        Assert.Null(result.Hotkey);
        Assert.Null(result.Win32Error);
        Assert.Contains("no native layer", result.Error);
        Assert.False(abort.IsCancellationRequested);
    }

    [Fact]
    public void Message_queue_failure_returns_failed_without_registering_or_cancelling()
    {
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative { EnsureMessageQueueError = new InvalidOperationException("queue failure") };

        AbortHotkeyRegistration result = Register(abort, fake);

        Assert.Equal(AbortHotkeyStatus.Failed, result.Status);
        Assert.Null(result.Hotkey);
        Assert.Contains("queue failure", result.Error);
        Assert.True(fake.QueueThread!.Join(Bound));
        Assert.Null(fake.RegisterThread);
        Assert.Null(fake.Registered);
        Assert.Equal(0, fake.UnregisterCount);
        Assert.False(abort.IsCancellationRequested);
    }

    [Fact]
    public void Press_after_caller_disposed_the_source_keeps_the_listener_alive()
    {
        var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative();
        WindowsAbortHotkey hotkey = Register(abort, fake).Hotkey!;
        abort.Dispose();

        fake.Press();

        WaitUntil(() => fake.GetMessageCalls >= 2);
        Assert.True(hotkey.IsListening);
        Assert.Equal(0, fake.UnregisterCount);
        hotkey.Dispose();
        Assert.Equal(1, fake.UnregisterCount);
    }

    [Fact]
    public void Message_loop_error_unregisters_stops_listening_and_cancels()
    {
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative();
        WindowsAbortHotkey hotkey = Register(abort, fake).Hotkey!;

        fake.Fail();

        Assert.True(abort.Token.WaitHandle.WaitOne(Bound));
        Assert.Equal(1, fake.UnregisterCount);
        Assert.False(hotkey.IsListening);
        hotkey.Dispose();
        Assert.Equal(1, fake.UnregisterCount);
    }

    [Fact]
    public void Message_loop_error_after_dispose_began_does_not_cancel()
    {
        using var abort = new CancellationTokenSource();
        var fake = new FakeWindowsHotkeyNative { FailInsteadOfQuit = true };
        WindowsAbortHotkey hotkey = Register(abort, fake).Hotkey!;

        // PostQuit runs after Dispose set its disposed state, and queues a loop failure instead of the quit.
        // Dispose joins the listener, so the failure has been handled by the time it returns.
        hotkey.Dispose();

        Assert.False(fake.RegisterThread!.IsAlive);
        Assert.Equal(1, fake.UnregisterCount);
        Assert.False(abort.IsCancellationRequested);
    }

    [Fact]
    public void Hotkey_sources_contain_no_hooks_or_input_injection()
    {
        string root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "Glimpse.sln")))
        {
            root = Path.GetDirectoryName(root)!;
        }

        Assert.NotNull(root);
        var forbidden = new Regex(@"SetWindowsHookEx|SendInput|keybd_event|mouse_event|SetCursorPos|GetAsyncKeyState|GetKeyState");
        foreach (string name in new[] { "WindowsAbortHotkey.cs", "WindowsHotkeyNative.cs" })
        {
            string text = File.ReadAllText(Path.Combine(root, "src", "Glimpse.Adapters", "Windows", name));
            Assert.DoesNotMatch(forbidden, text);
        }
    }

    private sealed class BlockingCapture : ICaptureSource
    {
        public ManualResetEventSlim Entered { get; } = new();

        public async ValueTask<Frame> CaptureAsync(CancellationToken cancellationToken)
        {
            Entered.Set();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

    private sealed class NoMatchFinder : IFinder
    {
        public ValueTask<FindResult> FindAsync(Frame frame, ImageTarget target, CancellationToken cancellationToken) =>
            ValueTask.FromResult(FindResult.NoMatch);
    }

    private sealed class NoInput : IInputController
    {
        public ValueTask ClickAsync(MatchPoint point, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("no input expected");
    }
}
