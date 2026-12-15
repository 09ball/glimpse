using Glimpse.Adapters.Windows;
using Glimpse.Core.Running;

namespace Glimpse.Adapters.Tests.Windows;

public class WindowsDesktopWorkerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static Task<T> Run<T>(WindowsDesktopWorker worker, Func<T> op, CancellationToken token = default, WorkKind kind = WorkKind.Capture) =>
        worker.RunAsync(kind, _ => op(), token);

    private static async Task<TException> Fails<TException>(Task task)
        where TException : Exception =>
        await Assert.ThrowsAnyAsync<TException>(async () => await task.WaitAsync(Timeout));

    [Fact]
    public void Startup_runs_the_dpi_sequence_on_a_dedicated_thread_and_restores_the_context_on_dispose()
    {
        var native = new FakeWindowsDesktopNative();
        var worker = new WindowsDesktopWorker(native);

        Assert.Equal(FakeWindowsDesktopNative.StartupCalls, native.Calls);
        Assert.Equal(-4, native.Context);
        Assert.Equal(worker.ThreadId, Assert.Single(native.ThreadIds));
        Assert.NotEqual(Environment.CurrentManagedThreadId, worker.ThreadId);

        worker.Dispose();

        Assert.True(worker.IsExited);
        Assert.Equal(100, native.Context);
        Assert.Null(worker.ExitError);
        Assert.Equal("SetDpi", native.Calls[^1]);
    }

    [Fact]
    public void A_restore_failure_at_exit_is_recorded()
    {
        var native = new FakeWindowsDesktopNative();
        var worker = new WindowsDesktopWorker(native);
        native.Script("SetDpi", 0);

        worker.Dispose();

        Assert.NotNull(worker.ExitError);
    }

    public static TheoryData<string> StartupFailures => new()
    {
        "probe fails",
        "probe throws",
        "context unreadable",
        "set fails",
        "set throws",
        "verification fails",
        "verification fails and restore fails",
    };

    [Theory]
    [MemberData(nameof(StartupFailures))]
    public void Startup_failure_is_reported_after_the_worker_has_exited(string scenario)
    {
        var native = new FakeWindowsDesktopNative();
        switch (scenario)
        {
            case "probe fails":
                native.ThrowAlways("Probe", new WindowsDesktopException(WindowsDesktopFailure.UnsupportedPlatform, "missing export"));
                break;
            case "probe throws":
                native.ThrowAlways("Probe", new InvalidOperationException("probe"));
                break;
            case "context unreadable":
                native.Script("GetDpi", 0);
                break;
            case "set fails":
                native.Script("SetDpi", 0);
                break;
            case "set throws":
                native.ThrowAlways("SetDpi", new InvalidOperationException("set"));
                break;
            case "verification fails":
                native.Script("EqualDpi", 0);
                break;
            default:
                native.Script("EqualDpi", 0);
                native.ScriptOnce("SetDpi", 100);
                native.ScriptOnce("SetDpi", 0);
                break;
        }

        var e = Assert.ThrowsAny<WindowsDesktopException>(() => new WindowsDesktopWorker(native));

        Assert.NotNull(native.LastThread);
        Assert.False(native.LastThread!.IsAlive);
        Assert.Equal(
            scenario == "probe fails" ? WindowsDesktopFailure.UnsupportedPlatform : WindowsDesktopFailure.StartupFailed,
            e.Failure);
        if (scenario is "probe fails" or "probe throws" or "context unreadable" or "set fails")
        {
            Assert.Equal(0, native.Calls.Count(c => c == "SetDpi") - (scenario == "set fails" ? 1 : 0));
        }

        if (scenario == "verification fails")
        {
            Assert.Equal("SetDpi", native.Calls[^1]);
            Assert.Equal(100, native.Context);
            Assert.Empty(e.CleanupErrors);
        }

        if (scenario == "verification fails and restore fails")
        {
            Assert.Single(e.CleanupErrors);
        }
    }

    [Fact]
    public async Task Work_runs_in_fifo_order_and_continuations_do_not_run_on_the_worker_thread()
    {
        var native = new FakeWindowsDesktopNative();
        using var worker = new WindowsDesktopWorker(native);
        var gate = new ManualResetEventSlim();
        var order = new List<int>();
        Task<int> first = Run(worker, () =>
        {
            gate.Wait(Timeout);
            order.Add(1);
            return Environment.CurrentManagedThreadId;
        });
        Task<int> second = Run(worker, () => { order.Add(2); return 0; });
        Task<int> third = Run(worker, () => { order.Add(3); return 0; });
        Task<int> continuationThread = second.ContinueWith(_ => Environment.CurrentManagedThreadId, TaskContinuationOptions.ExecuteSynchronously);

        gate.Set();
        await Task.WhenAll(first, second, third).WaitAsync(Timeout);

        Assert.Equal([1, 2, 3], order);
        Assert.Equal(worker.ThreadId, await first);
        Assert.NotEqual(worker.ThreadId, await continuationThread.WaitAsync(Timeout));
    }

    [Fact]
    public async Task Cancelling_a_queued_item_removes_it_and_releases_its_registration()
    {
        using var worker = new WindowsDesktopWorker(new FakeWindowsDesktopNative());
        var gate = new ManualResetEventSlim();
        bool ran = false;
        Task active = Run(worker, () => gate.Wait(Timeout));
        using var cts = new CancellationTokenSource();
        Task queued = Run(worker, () => ran = true, cts.Token);
        Assert.Equal(1, worker.ActiveRegistrations);

        await cts.CancelAsync();
        await Fails<OperationCanceledException>(queued);
        Assert.Equal(0, worker.ActiveRegistrations);
        gate.Set();
        await active.WaitAsync(Timeout);

        Assert.False(ran);
    }

    [Fact]
    public async Task Registrations_are_released_when_work_starts_and_completes()
    {
        using var worker = new WindowsDesktopWorker(new FakeWindowsDesktopNative());
        var gate = new ManualResetEventSlim();
        using var cts = new CancellationTokenSource();
        Task active = Run(worker, () => gate.Wait(Timeout), cts.Token);
        using var other = new CancellationTokenSource();
        Task queued = Run(worker, () => 1, other.Token);

        Assert.True(SpinWait.SpinUntil(() => worker.ActiveRegistrations == 1, Timeout));
        gate.Set();
        await Task.WhenAll(active, queued).WaitAsync(Timeout);

        Assert.Equal(0, worker.ActiveRegistrations);
        await cts.CancelAsync();
        Assert.True(active.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task A_token_cancelled_during_registration_completes_the_item_once_and_leaves_no_registration()
    {
        using var worker = new WindowsDesktopWorker(new FakeWindowsDesktopNative());
        var gate = new ManualResetEventSlim();
        Task active = Run(worker, () => gate.Wait(Timeout));
        using var cts = new CancellationTokenSource();
        worker.BeforeRegister = () => cts.Cancel();

        Task queued = Run(worker, () => 1, cts.Token);

        await Fails<OperationCanceledException>(queued);
        Assert.Equal(0, worker.ActiveRegistrations);
        gate.Set();
        await active.WaitAsync(Timeout);
    }

    [Fact]
    public async Task A_registration_that_arrives_after_the_item_finished_is_unregistered_immediately()
    {
        using var worker = new WindowsDesktopWorker(new FakeWindowsDesktopNative());
        using var cts = new CancellationTokenSource();
        var finished = new ManualResetEventSlim();
        worker.BeforeRegister = () =>
        {
            Assert.True(finished.Wait(Timeout));
            Assert.True(SpinWait.SpinUntil(() => worker.ActiveRegistrations == 0, Timeout));
        };
        Task<int> item = Run(worker, () => { finished.Set(); return 1; }, cts.Token);

        Assert.Equal(1, await item.WaitAsync(Timeout));

        Assert.Equal(0, worker.ActiveRegistrations);
    }

    [Fact]
    public async Task Dispose_fails_queued_work_lets_the_active_call_finish_and_joins_the_thread()
    {
        var worker = new WindowsDesktopWorker(new FakeWindowsDesktopNative());
        var gate = new ManualResetEventSlim();
        var entered = new ManualResetEventSlim();
        using var cts = new CancellationTokenSource();
        Task<int> active = Run(worker, () => { entered.Set(); gate.Wait(Timeout); return 42; });
        Assert.True(entered.Wait(Timeout));
        Task<int> queued = Run(worker, () => 1, cts.Token);
        Task<int> queued2 = Run(worker, () => 2);

        Task dispose = Task.Run(worker.Dispose);
        await Fails<ObjectDisposedException>(queued);
        await Fails<ObjectDisposedException>(queued2);
        Assert.False(dispose.IsCompleted);
        gate.Set();
        await dispose.WaitAsync(Timeout);

        Assert.Equal(42, await active);
        Assert.True(worker.IsExited);
        Assert.Equal(0, worker.ActiveRegistrations);
        await Fails<ObjectDisposedException>(Run(worker, () => 3));
        worker.Dispose();
    }

    [Fact]
    public async Task Disposed_outranks_every_other_rejection()
    {
        var worker = new WindowsDesktopWorker(new FakeWindowsDesktopNative());
        worker.Dispose();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Fails<ObjectDisposedException>(Run(worker, () => 1, cts.Token, WorkKind.Click));
    }

    [Fact]
    public async Task Session_fault_outranks_input_fault_and_cancellation_and_rejects_everything()
    {
        using var worker = new WindowsDesktopWorker(new FakeWindowsDesktopNative());
        var fault = new WindowsDesktopException(WindowsDesktopFailure.CleanupFailed, "leak") { FaultScope = WindowsDesktopFaultScope.Session };
        Task failing = Run<int>(worker, () => throw fault);
        Assert.Same(fault, await Fails<WindowsDesktopException>(failing));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        WindowsDesktopException click = await Fails<WindowsDesktopException>(Run(worker, () => 1, cts.Token, WorkKind.Click));
        WindowsDesktopException capture = await Fails<WindowsDesktopException>(Run(worker, () => 1));

        Assert.Equal(WindowsDesktopFailure.SessionFaulted, click.Failure);
        Assert.Equal(WindowsDesktopFailure.SessionFaulted, capture.Failure);
        Assert.True(SpinWait.SpinUntil(() => worker.IsExited, Timeout));
    }

    [Fact]
    public async Task Session_fault_drains_queued_work_without_running_it_and_releases_registrations()
    {
        using var worker = new WindowsDesktopWorker(new FakeWindowsDesktopNative());
        var gate = new ManualResetEventSlim();
        var entered = new ManualResetEventSlim();
        var fault = new WindowsDesktopException(WindowsDesktopFailure.CleanupFailed, "leak") { FaultScope = WindowsDesktopFaultScope.Session };
        bool ran = false;
        using var cts = new CancellationTokenSource();
        Task<int> active = Run<int>(worker, () => { entered.Set(); gate.Wait(Timeout); throw fault; });
        Assert.True(entered.Wait(Timeout));
        Task queued = Run(worker, () => ran = true, cts.Token);
        Task queuedClick = Run(worker, () => ran = true, default, WorkKind.Click);

        gate.Set();

        Assert.Same(fault, await Fails<WindowsDesktopException>(active));
        Assert.Equal(WindowsDesktopFailure.SessionFaulted, (await Fails<WindowsDesktopException>(queued)).Failure);
        Assert.Equal(WindowsDesktopFailure.SessionFaulted, (await Fails<WindowsDesktopException>(queuedClick)).Failure);
        Assert.False(ran);
        Assert.Equal(0, worker.ActiveRegistrations);
        await cts.CancelAsync();
    }

    [Fact]
    public async Task An_unexpected_exception_faults_the_session_and_is_reported_as_a_worker_fault()
    {
        using var worker = new WindowsDesktopWorker(new FakeWindowsDesktopNative());

        WindowsDesktopException e = await Fails<WindowsDesktopException>(Run<int>(worker, () => throw new InvalidOperationException("odd")));

        Assert.Equal(WindowsDesktopFailure.WorkerFaulted, e.Failure);
        Assert.IsType<InvalidOperationException>(e.InnerException);
        Assert.Equal(WindowsDesktopFailure.SessionFaulted, (await Fails<WindowsDesktopException>(Run(worker, () => 1))).Failure);
    }

    [Fact]
    public async Task A_failure_in_the_dequeue_hook_faults_the_session_and_still_completes_the_item()
    {
        using var worker = new WindowsDesktopWorker(new FakeWindowsDesktopNative());
        worker.AfterDequeue = _ => throw new InvalidOperationException("hook");

        WindowsDesktopException e = await Fails<WindowsDesktopException>(Run(worker, () => 1));

        Assert.Equal(WindowsDesktopFailure.WorkerFaulted, e.Failure);
    }

    [Fact]
    public async Task Cancellation_thrown_by_an_active_operation_cancels_the_task_without_faulting()
    {
        using var worker = new WindowsDesktopWorker(new FakeWindowsDesktopNative());
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Fails<OperationCanceledException>(Run<int>(worker, () => throw new OperationCanceledException(cts.Token)));

        Assert.Equal(1, await Run(worker, () => 1).WaitAsync(Timeout));
    }

    [Fact]
    public async Task Input_fault_is_checked_again_when_a_click_is_dequeued()
    {
        using var worker = new WindowsDesktopWorker(new FakeWindowsDesktopNative());
        var gate = new ManualResetEventSlim();
        var entered = new ManualResetEventSlim();
        var fault = new WindowsDesktopException(WindowsDesktopFailure.InputFaulted, "stuck") { FaultScope = WindowsDesktopFaultScope.Input };
        bool clickRan = false;
        Task<int> active = Run<int>(worker, () => { entered.Set(); gate.Wait(Timeout); throw fault; }, default, WorkKind.Click);
        Assert.True(entered.Wait(Timeout));
        Task click = Run(worker, () => clickRan = true, default, WorkKind.Click);
        Task capture = Run(worker, () => 5);

        gate.Set();

        await Fails<WindowsDesktopException>(active);
        Assert.Equal(WindowsDesktopFailure.InputFaulted, (await Fails<WindowsDesktopException>(click)).Failure);
        Assert.Equal(5, await ((Task<int>)capture).WaitAsync(Timeout));
        Assert.False(clickRan);
        Assert.Equal(WindowsDesktopFailure.InputFaulted, (await Fails<WindowsDesktopException>(Run(worker, () => 1, default, WorkKind.Click))).Failure);
        Assert.Equal(0, worker.ActiveRegistrations);
    }

    [Fact]
    public async Task Input_fault_outranks_cancellation_for_clicks_only()
    {
        using var worker = new WindowsDesktopWorker(new FakeWindowsDesktopNative());
        var fault = new WindowsDesktopException(WindowsDesktopFailure.InputFaulted, "stuck") { FaultScope = WindowsDesktopFaultScope.Input };
        await Fails<WindowsDesktopException>(Run<int>(worker, () => throw fault, default, WorkKind.Click));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        Assert.Equal(WindowsDesktopFailure.InputFaulted, (await Fails<WindowsDesktopException>(Run(worker, () => 1, cts.Token, WorkKind.Click))).Failure);
        await Fails<OperationCanceledException>(Run(worker, () => 1, cts.Token));
    }

    [Fact]
    public async Task Session_helpers_dispose_cleanly_and_reject_later_work()
    {
        var native = new FakeWindowsDesktopNative();
        var session = new WindowsDesktopSession(native);
        await session.CaptureSource.CaptureAsync(CancellationToken.None);

        session.Dispose();

        Assert.True(session.Worker.IsExited);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await session.CaptureSource.CaptureAsync(CancellationToken.None));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await session.InputController.ClickAsync(new MatchPoint(0, 0), CancellationToken.None));
    }
}
