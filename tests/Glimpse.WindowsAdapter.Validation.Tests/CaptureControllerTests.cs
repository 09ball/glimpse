using Glimpse.WindowsAdapter.Validation.Worker;

namespace Glimpse.WindowsAdapter.Validation.Tests;

public class CaptureControllerTests
{
    [Fact]
    public void Nothing_is_captured_at_startup()
    {
        var launcher = new FakeLauncher();
        var controller = Samples.Controller(launcher);

        Assert.Equal(0, launcher.StartCount);
        Assert.Equal(CaptureState.Idle, controller.State);
        Assert.True(controller.CanCapture);
    }

    [Fact]
    public async Task An_explicit_capture_starts_one_worker_and_reports_success_after_it_exits()
    {
        var launcher = new FakeLauncher();
        var controller = Samples.Controller(launcher);

        Task<CaptureOutcome> task = controller.CaptureAsync();
        FakeWorker worker = await Samples.Within(launcher.Started);
        worker.Report(Samples.Ok());
        worker.Exit();
        CaptureOutcome outcome = await Samples.Within(task);

        Assert.Equal(CaptureState.Success, outcome.State);
        Assert.Equal(1, launcher.StartCount);
        Assert.Equal(1920, outcome.Report!.Frame!.Width);
        Assert.Equal(0, worker.KillCount);
        Assert.True(worker.Disposed);
        Assert.True(controller.CanCapture);
    }

    [Fact]
    public async Task A_second_capture_is_refused_while_one_is_running()
    {
        var launcher = new FakeLauncher();
        var controller = Samples.Controller(launcher);
        Task<CaptureOutcome> task = controller.CaptureAsync();
        FakeWorker worker = await Samples.Within(launcher.Started);

        Assert.False(controller.CanCapture);
        Assert.Throws<InvalidOperationException>(() => { _ = controller.CaptureAsync(); });
        Assert.Equal(1, launcher.StartCount);

        worker.Report(Samples.Ok());
        worker.Exit();
        await Samples.Within(task);
    }

    [Fact]
    public async Task A_worker_error_report_is_an_error_state()
    {
        var launcher = new FakeLauncher();
        var controller = Samples.Controller(launcher);
        Task<CaptureOutcome> task = controller.CaptureAsync();
        FakeWorker worker = await Samples.Within(launcher.Started);

        worker.Report(WorkerReport.Failure("CaptureFailed", "BitBlt failed"));
        worker.Exit();
        CaptureOutcome outcome = await Samples.Within(task);

        Assert.Equal(CaptureState.Error, outcome.State);
        Assert.Equal("BitBlt failed", outcome.Message);
        Assert.True(controller.CanCapture);
    }

    [Fact]
    public async Task A_worker_that_exits_without_a_report_is_an_error()
    {
        var launcher = new FakeLauncher();
        var controller = Samples.Controller(launcher);
        Task<CaptureOutcome> task = controller.CaptureAsync();
        FakeWorker worker = await Samples.Within(launcher.Started);

        worker.Exit();
        worker.Report(null);

        Assert.Equal(CaptureState.Error, (await Samples.Within(task)).State);
    }

    [Fact]
    public async Task A_launch_failure_is_an_error_and_capture_stays_available()
    {
        var launcher = new FakeLauncher { StartError = new FileNotFoundException("worker missing") };
        var controller = Samples.Controller(launcher);

        CaptureOutcome outcome = await Samples.Within(controller.CaptureAsync());

        Assert.Equal(CaptureState.Error, outcome.State);
        Assert.Contains("worker missing", outcome.Message);
        Assert.True(controller.CanCapture);
    }

    [Fact]
    public async Task A_success_report_from_a_worker_that_must_be_killed_is_not_a_success()
    {
        var launcher = new FakeLauncher();
        launcher.Worker.OnKill = w => w.Exit();
        var controller = Samples.Controller(launcher);
        Task<CaptureOutcome> task = controller.CaptureAsync();
        FakeWorker worker = await Samples.Within(launcher.Started);

        worker.Report(Samples.Ok());
        CaptureOutcome outcome = await Samples.Within(task);

        Assert.Equal(CaptureState.Error, outcome.State);
        Assert.Equal(1, worker.KillCount);
    }

    [Fact]
    public async Task Cancel_asks_the_worker_first_and_does_not_kill_one_that_exits()
    {
        var launcher = new FakeLauncher();
        launcher.Worker.OnCancel = w => w.Exit();
        var controller = Samples.Controller(launcher);
        Task<CaptureOutcome> task = controller.CaptureAsync();
        FakeWorker worker = await Samples.Within(launcher.Started);

        Assert.True(controller.Cancel());
        CaptureOutcome outcome = await Samples.Within(task);

        Assert.Equal(CaptureState.Cancelled, outcome.State);
        Assert.Equal(1, worker.CancelCount);
        Assert.Equal(0, worker.KillCount);
        Assert.True(controller.CanCapture);
    }

    [Fact]
    public async Task Cancel_terminates_a_worker_that_ignores_the_request_and_confirms_the_exit()
    {
        var launcher = new FakeLauncher();
        launcher.Worker.OnKill = w => w.Exit();
        var controller = Samples.Controller(launcher);
        Task<CaptureOutcome> task = controller.CaptureAsync();
        FakeWorker worker = await Samples.Within(launcher.Started);

        controller.Cancel();
        CaptureOutcome outcome = await Samples.Within(task);

        Assert.Equal(CaptureState.Cancelled, outcome.State);
        Assert.Equal((1, 1), (worker.CancelCount, worker.KillCount));
        Assert.True(controller.CanCapture);
    }

    [Fact]
    public async Task Unconfirmed_termination_is_hung_and_disables_capture()
    {
        var launcher = new FakeLauncher();
        var controller = Samples.Controller(launcher);
        Task<CaptureOutcome> task = controller.CaptureAsync();
        FakeWorker worker = await Samples.Within(launcher.Started);

        controller.Cancel();
        CaptureOutcome outcome = await Samples.Within(task);

        Assert.Equal(CaptureState.Hung, outcome.State);
        Assert.Equal(1, worker.KillCount);
        Assert.False(controller.CanCapture);
        Assert.Throws<InvalidOperationException>(() => { _ = controller.CaptureAsync(); });
        Assert.Equal(1, launcher.StartCount);
    }

    [Fact]
    public async Task A_result_that_arrives_after_cancel_never_becomes_a_success()
    {
        var launcher = new FakeLauncher();
        launcher.Worker.OnCancel = w =>
        {
            w.Report(Samples.Ok());
            w.Exit();
        };
        var controller = Samples.Controller(launcher);
        Task<CaptureOutcome> task = controller.CaptureAsync();
        await Samples.Within(launcher.Started);

        controller.Cancel();
        CaptureOutcome outcome = await Samples.Within(task);

        Assert.Equal(CaptureState.Cancelled, outcome.State);
        Assert.Null(outcome.Report);
    }

    [Fact]
    public async Task A_deadline_stops_the_worker_and_reports_a_timeout()
    {
        var launcher = new FakeLauncher();
        launcher.Worker.OnCancel = w => w.Exit();
        var controller = Samples.Controller(launcher, deadlines: Samples.ShortCapture);

        CaptureOutcome outcome = await Samples.Within(controller.CaptureAsync());

        Assert.Equal(CaptureState.TimedOut, outcome.State);
        Assert.Equal(1, launcher.Worker.CancelCount);
        Assert.Equal(0, launcher.Worker.KillCount);
    }

    [Fact]
    public async Task A_result_that_arrives_after_the_deadline_never_becomes_a_success()
    {
        var launcher = new FakeLauncher();
        launcher.Worker.OnCancel = w =>
        {
            w.Report(Samples.Ok());
            w.Exit();
        };
        var controller = Samples.Controller(launcher, deadlines: Samples.ShortCapture);

        CaptureOutcome outcome = await Samples.Within(controller.CaptureAsync());

        Assert.Equal(CaptureState.TimedOut, outcome.State);
        Assert.Null(outcome.Report);
    }

    [Fact]
    public async Task A_timeout_with_an_unkillable_worker_is_hung()
    {
        var launcher = new FakeLauncher();
        var controller = Samples.Controller(launcher, deadlines: Samples.ShortCapture);

        CaptureOutcome outcome = await Samples.Within(controller.CaptureAsync());

        Assert.Equal(CaptureState.Hung, outcome.State);
        Assert.False(controller.CanCapture);
    }

    [Fact]
    public async Task Cancel_does_nothing_when_no_capture_is_running()
    {
        var launcher = new FakeLauncher();
        var controller = Samples.Controller(launcher);

        Assert.False(controller.Cancel());
        await Task.Yield();
        Assert.Equal(0, launcher.StartCount);
    }

    [Fact]
    public async Task The_hotkey_cancels_a_running_capture()
    {
        var launcher = new FakeLauncher();
        launcher.Worker.OnCancel = w => w.Exit();
        var hotkeys = new FakeHotkeys();
        var controller = Samples.Controller(launcher, hotkeys);
        Task<CaptureOutcome> task = controller.CaptureAsync();
        await Samples.Within(launcher.Started);

        hotkeys.Pressed!();

        Assert.Equal(CaptureState.Cancelled, (await Samples.Within(task)).State);
    }

    [Fact]
    public void A_failed_hotkey_registration_refuses_capture_and_never_starts_a_worker()
    {
        var launcher = new FakeLauncher();
        var controller = new CaptureController(launcher, new FakeHotkeys { Error = "key is taken" }, Samples.Fast);

        Assert.False(controller.Enable());
        Assert.False(controller.CanCapture);
        Assert.Equal("key is taken", controller.HotkeyError);
        Assert.Throws<InvalidOperationException>(() => { _ = controller.CaptureAsync(); });
        Assert.Equal(0, launcher.StartCount);
    }

    [Fact]
    public void Capture_is_refused_until_the_hotkey_is_registered()
    {
        var controller = new CaptureController(new FakeLauncher(), new FakeHotkeys(), Samples.Fast);

        Assert.False(controller.CanCapture);
        Assert.Throws<InvalidOperationException>(() => { _ = controller.CaptureAsync(); });
    }

    [Fact]
    public async Task Dispose_unregisters_the_hotkey_and_is_clean_when_idle()
    {
        var hotkeys = new FakeHotkeys();
        var controller = Samples.Controller(new FakeLauncher(), hotkeys);

        await controller.DisposeAsync();

        Assert.True(hotkeys.Disposed);
        Assert.True(controller.DisposedCleanly);
        Assert.False(controller.CanCapture);
    }

    [Fact]
    public async Task Dispose_while_capturing_stops_the_worker_and_is_clean_when_it_exits()
    {
        var launcher = new FakeLauncher();
        launcher.Worker.OnCancel = w => w.Exit();
        var controller = Samples.Controller(launcher);
        Task<CaptureOutcome> task = controller.CaptureAsync();
        await Samples.Within(launcher.Started);

        await controller.DisposeAsync();

        Assert.Equal(CaptureState.Cancelled, (await Samples.Within(task)).State);
        Assert.True(controller.DisposedCleanly);
        Assert.True(launcher.Worker.Disposed);
    }

    [Fact]
    public async Task Dispose_does_not_claim_a_clean_shutdown_when_termination_is_unconfirmed()
    {
        var launcher = new FakeLauncher();
        var controller = Samples.Controller(launcher);
        Task<CaptureOutcome> task = controller.CaptureAsync();
        await Samples.Within(launcher.Started);

        await controller.DisposeAsync();

        Assert.Equal(CaptureState.Hung, (await Samples.Within(task)).State);
        Assert.False(controller.DisposedCleanly);
    }

    [Fact]
    public void The_default_deadlines_are_finite_and_positive_and_not_the_rejected_values()
    {
        ValidationDeadlines d = ValidationDeadlines.Default;

        Assert.All([d.Capture, d.CooperativeGrace, d.ExitAfterKill], t => Assert.InRange(t, TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(1)));
        Assert.NotEqual(
            (TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2)),
            (d.Capture, d.CooperativeGrace, d.ExitAfterKill));
    }
}
