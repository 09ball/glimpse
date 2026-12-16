using Glimpse.Adapters.Windows;
using Glimpse.Core.Running;
using Glimpse.WindowsAdapter.Validation.Worker;

namespace Glimpse.WindowsAdapter.Validation.Tests;

public class MetadataTests
{
    private sealed class FakeSource(Func<ValueTask<Frame>> capture) : ICaptureSource
    {
        public ValueTask<Frame> CaptureAsync(CancellationToken cancellationToken) => capture();
    }

    private static Frame SmallFrame() => Frame.CreatePacked(3, 2, FramePixelFormat.Bgr24, new byte[18]);

    private static Task<WorkerReport> Run(Func<ValueTask<Frame>> capture, WindowsMonitorBounds? bounds, double? scale, CancellationToken token = default) =>
        CaptureRun.RunAsync(new FakeSource(capture), () => bounds, () => scale, token);

    [Fact]
    public async Task A_frame_is_reduced_to_dimensions_format_stride_bounds_and_measured_scale()
    {
        WorkerReport report = await Run(() => ValueTask.FromResult(SmallFrame()), new WindowsMonitorBounds(-5, 7, 3, 2), 1.5);

        Assert.Equal(WorkerReport.Ok, report.Status);
        Assert.Equal(new FrameInfo(3, 2, "Bgr24", 9), report.Frame);
        Assert.Equal(new MonitorBoundsInfo(-5, 7, 3, 2), report.Monitor);
        Assert.Equal(1.5, report.DisplayScale);
    }

    [Fact]
    public async Task An_unmeasured_scale_stays_null_and_is_never_inferred_from_the_frame()
    {
        WorkerReport report = await Run(() => ValueTask.FromResult(SmallFrame()), new WindowsMonitorBounds(0, 0, 3, 2), null);

        Assert.Null(report.DisplayScale);
        Assert.Equal(ResultFormatter.Unavailable, ResultFormatter.Scale(report));
    }

    [Fact]
    public async Task Missing_adapter_bounds_are_an_error_not_a_guess()
    {
        WorkerReport report = await Run(() => ValueTask.FromResult(SmallFrame()), null, 1.0);

        Assert.Equal(WorkerReport.Error, report.Status);
        Assert.Null(report.Frame);
    }

    [Fact]
    public async Task Adapter_failures_are_reported_with_their_kind()
    {
        WorkerReport report = await Run(
            () => throw new WindowsDesktopException(WindowsDesktopFailure.CaptureFailed, "BitBlt failed"),
            null,
            null);

        Assert.Equal((WorkerReport.Error, "CaptureFailed", "BitBlt failed"), (report.Status, report.ErrorKind, report.ErrorMessage));
    }

    [Fact]
    public async Task Unexpected_exceptions_are_reported_as_errors()
    {
        WorkerReport report = await Run(() => throw new InvalidOperationException("boom"), null, null);

        Assert.Equal((WorkerReport.Error, "InvalidOperationException"), (report.Status, report.ErrorKind));
    }

    [Fact]
    public async Task Cancellation_is_reported_as_cancelled()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        WorkerReport report = await Run(() => throw new OperationCanceledException(cts.Token), null, null, cts.Token);

        Assert.Equal(WorkerReport.Cancelled, report.Status);
    }

    [Fact]
    public async Task The_serialized_report_carries_no_pixel_data()
    {
        WorkerReport report = await Run(() => ValueTask.FromResult(SmallFrame()), new WindowsMonitorBounds(0, 0, 3, 2), 1.0);

        string json = WorkerProtocol.Serialize(report);

        Assert.DoesNotContain("Pixels", json, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(report, WorkerProtocol.TryParse(json));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"Status\":\"bogus\"}")]
    public void Malformed_worker_output_is_not_a_report(string? line) => Assert.Null(WorkerProtocol.TryParse(line));

    [Theory]
    [InlineData(96u, 1.0)]
    [InlineData(120u, 1.25)]
    [InlineData(144u, 1.5)]
    public void Scale_comes_from_dpi_only(uint dpi, double expected) => Assert.Equal(expected, DisplayScale.FromDpi(dpi));

    [Fact]
    public void A_zero_dpi_is_unavailable() => Assert.Null(DisplayScale.FromDpi(0));

    [Fact]
    public void Display_scale_is_unavailable_off_windows()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Null(DisplayScale.MeasurePrimary());
        }
    }

    [Fact]
    public void Formatting_shows_not_measured_before_a_capture_and_the_values_after()
    {
        Assert.Equal(ResultFormatter.NotCaptured, ResultFormatter.Monitor(null));
        Assert.Equal(ResultFormatter.NotCaptured, ResultFormatter.Frame(null));
        Assert.Equal(ResultFormatter.NotCaptured, ResultFormatter.Scale(null));

        WorkerReport ok = Samples.Ok(1.25);
        Assert.Contains("1920 x 1080", ResultFormatter.Monitor(ok));
        Assert.Contains("stride 5760", ResultFormatter.Frame(ok));
        Assert.Contains("Bgr24", ResultFormatter.Frame(ok));
        Assert.StartsWith("125%", ResultFormatter.Scale(ok));
        Assert.Equal(ResultFormatter.Unavailable, ResultFormatter.Scale(Samples.Ok(null)));
    }

    [Fact]
    public void Every_state_has_a_distinct_label()
    {
        string[] labels = Enum.GetValues<CaptureState>().Select(ResultFormatter.StateLabel).ToArray();

        Assert.Equal(labels.Length, labels.Distinct().Count());
        Assert.Contains("HUNG/INCOMPLETE", labels);
    }
}
