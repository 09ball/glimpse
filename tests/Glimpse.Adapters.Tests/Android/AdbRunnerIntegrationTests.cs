using Glimpse.Adapters.Android;
using Glimpse.Core.Flows;
using Glimpse.Core.Running;
using Glimpse.Synthetic;

namespace Glimpse.Adapters.Tests.Android;

/// <summary>The runner driving the ADB adapter over a fake transport. No adb, server or device is involved.</summary>
public class AdbRunnerIntegrationTests
{
    private sealed class FixedFinder(MatchPoint? point) : IFinder
    {
        public ValueTask<FindResult> FindAsync(Frame frame, ImageTarget target, CancellationToken cancellationToken) =>
            ValueTask.FromResult(point is { } p ? FindResult.Match(p) : FindResult.NoMatch);
    }

    private static (FlowRunner Runner, FakeAdbTransport Transport, TempDir Dir) Create(MatchPoint? match, string deviceList = "dev-1\tdevice\n")
    {
        var transport = new FakeAdbTransport { DeviceList = deviceList };
        byte[] png = PngBuilder.EncodeRgb(SyntheticImages.Pattern(3, 20, 10));
        transport.Output = c => c == "exec:screencap -p" ? png : [];
        var session = new AdbDeviceSession("dev-1", transport);
        var dir = new TempDir();
        dir.Write("target.png", [1]);
        return (new FlowRunner(session.CaptureSource, new FixedFinder(match), session.InputController), transport, dir);
    }

    private static Flow Click(int clicks) => new(1, [new ImageStep("target.png", 0.9, 2000, false, clicks, 5000)]);

    [Fact]
    public async Task Click_count_sends_that_many_taps_at_the_matched_point()
    {
        (FlowRunner runner, FakeAdbTransport transport, TempDir dir) = Create(new MatchPoint(5, 6));
        using (dir)
        {
            FlowRunResult result = await runner.RunAsync(Click(3), dir.Path, CancellationToken.None);

            Assert.Equal(FlowRunStatus.Completed, result.Status);
            Assert.Equal(["exec:input tap 5 6", "exec:input tap 5 6", "exec:input tap 5 6"], transport.Commands.Where(c => c.Contains("tap")));
        }
    }

    [Fact]
    public async Task Unavailable_device_is_a_capture_failure()
    {
        (FlowRunner runner, FakeAdbTransport transport, TempDir dir) = Create(new MatchPoint(1, 1), "dev-1\tunauthorized\n");
        using (dir)
        {
            FlowRunResult result = await runner.RunAsync(Click(1), dir.Path, CancellationToken.None);

            Assert.Equal(FlowRunStatus.Failed, result.Status);
            Assert.Equal(StepFailureKind.CaptureFailed, result.Failure!.Kind);
            Assert.IsType<AdbDeviceException>(result.Failure.Exception);
            Assert.Empty(transport.Commands);
        }
    }

    [Fact]
    public async Task Out_of_bounds_match_is_an_input_failure_and_sends_nothing()
    {
        (FlowRunner runner, FakeAdbTransport transport, TempDir dir) = Create(new MatchPoint(20, 5));
        using (dir)
        {
            FlowRunResult result = await runner.RunAsync(Click(2), dir.Path, CancellationToken.None);

            Assert.Equal(StepFailureKind.InputFailed, result.Failure!.Kind);
            Assert.DoesNotContain(transport.Commands, c => c.Contains("tap"));
        }
    }

    [Fact]
    public async Task A_failed_tap_stops_the_step_and_is_not_retried()
    {
        (FlowRunner runner, FakeAdbTransport transport, TempDir dir) = Create(new MatchPoint(1, 1));
        using (dir)
        {
            transport.Output = c => c == "exec:screencap -p"
                ? PngBuilder.EncodeRgb(SyntheticImages.Pattern(3, 20, 10))
                : "Error\n"u8.ToArray();

            FlowRunResult result = await runner.RunAsync(Click(3), dir.Path, CancellationToken.None);

            Assert.Equal(StepFailureKind.InputFailed, result.Failure!.Kind);
            Assert.Single(transport.Commands, c => c.Contains("tap"));
        }
    }

    [Fact]
    public async Task Cancellation_while_a_tap_is_in_flight_cancels_the_run_and_closes_sockets()
    {
        (FlowRunner runner, FakeAdbTransport transport, TempDir dir) = Create(new MatchPoint(1, 1));
        using (dir)
        {
            using var cts = new CancellationTokenSource();
            transport.Output = c => c == "exec:screencap -p"
                ? PngBuilder.EncodeRgb(SyntheticImages.Pattern(3, 20, 10))
                : [];
            transport.BlockTapRead = true;
            Task<FlowRunResult> run = runner.RunAsync(Click(1), dir.Path, cts.Token);
            await transport.ReadBlocked.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cts.Cancel();

            FlowRunResult result = await run;

            Assert.Equal(FlowRunStatus.Cancelled, result.Status);
            Assert.Equal(transport.ChannelsOpened, transport.ChannelsDisposed);
        }
    }
}
