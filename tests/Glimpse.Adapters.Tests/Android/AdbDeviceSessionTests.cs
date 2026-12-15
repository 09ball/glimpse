using System.Globalization;
using Glimpse.Adapters.Android;
using Glimpse.Core.Running;
using Glimpse.Synthetic;

namespace Glimpse.Adapters.Tests.Android;

public class AdbDeviceSessionTests
{
    private const string Serial = "emulator-5554";

    private static (AdbDeviceSession Session, FakeAdbTransport Transport, BgrImage Image) Create(
        string deviceList = $"{Serial}\tdevice\n",
        int width = 12,
        int height = 8,
        TimeSpan? timeout = null)
    {
        var image = SyntheticImages.Pattern(7, width, height);
        var transport = new FakeAdbTransport { DeviceList = deviceList };
        byte[] png = PngBuilder.EncodeRgb(image);
        transport.Output = command => command == "exec:screencap -p" ? png : [];
        var session = new AdbDeviceSession(Serial, transport, new AdbSessionOptions { OperationTimeout = timeout ?? TimeSpan.FromSeconds(10) });
        return (session, transport, image);
    }

    private static async Task<AdbDeviceException> Fail(Func<ValueTask> action) =>
        await Assert.ThrowsAsync<AdbDeviceException>(async () => await action());

    // --- serial selection -------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a b")]
    [InlineData("a\nb")]
    [InlineData("é")]
    public void Constructor_rejects_empty_or_unsafe_serial(string serial)
    {
        var e = Assert.Throws<AdbDeviceException>(() => new AdbDeviceSession(serial, new FakeAdbTransport()));
        Assert.Equal(AdbDeviceFailure.InvalidSerial, e.Failure);
    }

    [Fact]
    public async Task Capture_addresses_only_the_exact_serial_among_several_devices()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create($"other-1\tdevice\n{Serial}\tdevice\nemulator-5556\tdevice\n");

        await session.CaptureSource.CaptureAsync(CancellationToken.None);

        Assert.Equal([Serial], transport.Selected);
        Assert.Equal(["exec:screencap -p"], transport.Commands);
    }

    [Theory]
    [InlineData("", AdbDeviceFailure.DeviceNotFound)]
    [InlineData("other-1\tdevice\n", AdbDeviceFailure.DeviceNotFound)]
    [InlineData("EMULATOR-5554\tdevice\n", AdbDeviceFailure.DeviceNotFound)]
    [InlineData("emulator-5554\toffline\n", AdbDeviceFailure.DeviceOffline)]
    [InlineData("emulator-5554\tunauthorized\n", AdbDeviceFailure.DeviceUnauthorized)]
    [InlineData("emulator-5554\tbootloader\n", AdbDeviceFailure.DeviceUnavailable)]
    [InlineData("emulator-5554\tdevice\nemulator-5554\tdevice\n", AdbDeviceFailure.DeviceUnavailable)]
    public async Task Missing_wrong_or_unusable_device_fails_without_selecting_anything(string list, AdbDeviceFailure expected)
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create(list);

        AdbDeviceException e = await Fail(() => Discard(session.CaptureSource.CaptureAsync(CancellationToken.None)));

        Assert.Equal(expected, e.Failure);
        Assert.Empty(transport.Selected);
        Assert.Empty(transport.Commands);
        Assert.Equal(transport.ChannelsOpened, transport.ChannelsDisposed);
    }

    [Fact]
    public async Task Reconnect_uses_only_the_configured_serial()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create("");
        await Fail(() => Discard(session.CaptureSource.CaptureAsync(CancellationToken.None)));

        // A different device appears first, then the configured one comes back.
        transport.DeviceList = "other-1\tdevice\n";
        await Fail(() => Discard(session.CaptureSource.CaptureAsync(CancellationToken.None)));
        Assert.Empty(transport.Selected);

        transport.DeviceList = $"other-1\tdevice\n{Serial}\tdevice\n";
        Frame frame = await session.CaptureSource.CaptureAsync(CancellationToken.None);

        Assert.Equal(12, frame.Width);
        Assert.Equal([Serial], transport.Selected);
    }

    [Fact]
    public async Task Selection_failure_is_a_device_failure_and_nothing_is_executed()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create();
        transport.SelectFailure = new IOException("device 'emulator-5554' not found");

        AdbDeviceException e = await Fail(() => Discard(session.CaptureSource.CaptureAsync(CancellationToken.None)));

        Assert.Equal(AdbDeviceFailure.DeviceNotFound, e.Failure);
        Assert.Empty(transport.Commands);
    }

    [Fact]
    public async Task List_failure_is_a_transport_failure()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create();
        transport.ListFailure = new IOException("connection refused");

        AdbDeviceException e = await Fail(() => Discard(session.CaptureSource.CaptureAsync(CancellationToken.None)));

        Assert.Equal(AdbDeviceFailure.TransportFailed, e.Failure);
        Assert.Equal(transport.ChannelsOpened, transport.ChannelsDisposed);
    }

    // --- capture ---------------------------------------------------------------------------------------

    [Fact]
    public async Task Capture_returns_a_packed_bgr_frame_with_the_screenshot_pixels()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, BgrImage image) = Create(width: 13, height: 9);
        transport.ChunkSize = 37;

        Frame frame = await session.CaptureSource.CaptureAsync(CancellationToken.None);

        Assert.Equal(13, frame.Width);
        Assert.Equal(9, frame.Height);
        Assert.Equal(FramePixelFormat.Bgr24, frame.Format);
        Assert.Equal(13 * 3, frame.StrideBytes);
        Assert.Equal(13 * 9 * 3, frame.Pixels.Length);
        Assert.True(image.Pixels.AsSpan().SequenceEqual(frame.Pixels.Span));
    }

    [Fact]
    public async Task Capture_accepts_an_rgba_screenshot_and_drops_alpha()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, BgrImage image) = Create(width: 6, height: 5);
        byte[] png = PngBuilder.EncodeRgba(image, 255);
        transport.Output = _ => png;

        Frame frame = await session.CaptureSource.CaptureAsync(CancellationToken.None);

        Assert.Equal(FramePixelFormat.Bgr24, frame.Format);
        Assert.Equal(6 * 3, frame.StrideBytes);
        Assert.True(image.Pixels.AsSpan().SequenceEqual(frame.Pixels.Span));
    }

    [Fact]
    public async Task Corrupt_or_truncated_screenshots_are_rejected()
    {
        byte[] good = PngBuilder.EncodeRgb(SyntheticImages.Pattern(1, 8, 8));
        byte[] badSignature = (byte[])good.Clone();
        badSignature[1] ^= 0xFF;
        byte[] badCrc = (byte[])good.Clone();
        badCrc[8 + 8 + 5] ^= 0x01; // inside the IHDR data
        byte[] truncated = good[..(good.Length - 20)];
        byte[] noIend = good[..(good.Length - 12)];
        byte[] trailing = [.. good, 0];
        byte[] badStream = PngBuilder.Assemble(PngBuilder.Ihdr(8, 8, 8, 2), PngBuilder.Chunk("IDAT", [1, 2, 3, 4, 5]), PngBuilder.Iend());
        byte[] text = "Error: screencap failed\n"u8.ToArray();

        foreach (byte[] bytes in new[] { badSignature, badCrc, truncated, noIend, trailing, badStream, text, [] })
        {
            (AdbDeviceSession session, FakeAdbTransport transport, _) = Create();
            transport.Output = _ => bytes;
            AdbDeviceException e = await Fail(() => Discard(session.CaptureSource.CaptureAsync(CancellationToken.None)));
            Assert.Equal(AdbDeviceFailure.InvalidScreenshot, e.Failure);
        }
    }

    [Theory]
    [InlineData(0u, 10u)]
    [InlineData(10u, 0u)]
    [InlineData(8193u, 1u)]
    [InlineData(1u, 8193u)]
    [InlineData(8000u, 4001u)] // 32,008,000 px: each side fine, too many pixels
    [InlineData(uint.MaxValue, uint.MaxValue)]
    public async Task Zero_or_over_limit_dimensions_are_rejected_before_decoding(uint width, uint height)
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create();
        byte[] png = PngBuilder.Assemble(PngBuilder.Ihdr(width, height, 8, 2), PngBuilder.Idat(new byte[16]), PngBuilder.Iend());
        transport.Output = _ => png;

        AdbDeviceException e = await Fail(() => Discard(session.CaptureSource.CaptureAsync(CancellationToken.None)));

        Assert.Equal(AdbDeviceFailure.InvalidScreenshot, e.Failure);
    }

    [Fact]
    public async Task Oversized_data_is_rejected_without_buffering_beyond_the_limit()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create();
        transport.ChunkSize = 1024 * 1024;
        byte[] huge = new byte[ScreenshotLimits.MaxEncodedBytes + 5 * 1024 * 1024];
        transport.Output = _ => huge;

        AdbDeviceException e = await Fail(() => Discard(session.CaptureSource.CaptureAsync(CancellationToken.None)));

        Assert.Equal(AdbDeviceFailure.InvalidScreenshot, e.Failure);
        Assert.True(transport.BytesServed <= ScreenshotLimits.MaxEncodedBytes + 1L + transport.ChunkSize);
    }

    [Fact]
    public async Task Bounded_read_accepts_exactly_the_limit_and_rejects_one_more()
    {
        var transport = new FakeAdbTransport { ChunkSize = 3 };
        transport.Output = _ => new byte[10];
        using (IAdbChannel exact = transport.OpenChannel())
        {
            await exact.StartExecAsync("x", CancellationToken.None);
            byte[]? ok = await BoundedRead.ReadToEndAsync(exact, 10, CancellationToken.None);
            Assert.Equal(10, ok!.Length);
        }

        transport.Output = _ => new byte[11];
        using IAdbChannel over = transport.OpenChannel();
        await over.StartExecAsync("x", CancellationToken.None);
        Assert.Null(await BoundedRead.ReadToEndAsync(over, 10, CancellationToken.None));
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(5, -1)]
    [InlineData(8193, 1)]
    [InlineData(8000, 4001)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public void Decoder_rejects_sizes_outside_the_frame_bounds_without_overflow(int width, int height)
    {
        var e = Assert.Throws<AdbDeviceException>(() => ScreenshotDecoder.Decode([1, 2, 3], width, height));
        Assert.Equal(AdbDeviceFailure.InvalidScreenshot, e.Failure);
    }

    [Fact]
    public async Task Disconnect_during_the_stream_is_a_transport_failure_and_closes_the_socket()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create();
        transport.ChunkSize = 16;
        transport.ReadFailure = (64, new IOException("connection reset"));

        AdbDeviceException e = await Fail(() => Discard(session.CaptureSource.CaptureAsync(CancellationToken.None)));

        Assert.Equal(AdbDeviceFailure.TransportFailed, e.Failure);
        Assert.Equal(transport.ChannelsOpened, transport.ChannelsDisposed);
    }

    // --- timeout and cancellation ----------------------------------------------------------------------

    [Fact]
    public async Task Capture_timeout_is_a_timeout_failure_and_closes_the_operation_socket()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create(timeout: TimeSpan.FromMilliseconds(150));
        transport.BlockReadAfter = 0;

        AdbDeviceException e = await Fail(() => Discard(session.CaptureSource.CaptureAsync(CancellationToken.None)));

        Assert.Equal(AdbDeviceFailure.Timeout, e.Failure);
        Assert.Equal(transport.ChannelsOpened, transport.ChannelsDisposed);
    }

    [Fact]
    public async Task Cancellation_during_stream_io_aborts_the_read_and_surfaces_as_cancellation()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create();
        transport.BlockReadAfter = 0;
        using var cts = new CancellationTokenSource();

        Task<Frame> pending = session.CaptureSource.CaptureAsync(cts.Token).AsTask();
        await transport.ReadBlocked.Task;
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        Assert.Equal(transport.ChannelsOpened, transport.ChannelsDisposed);
    }

    [Fact]
    public async Task A_cancelled_token_does_nothing()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await session.CaptureSource.CaptureAsync(cts.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await session.InputController.ClickAsync(new MatchPoint(0, 0), cts.Token));

        Assert.Equal(0, transport.ChannelsOpened);
    }

    [Fact]
    public async Task A_disposed_session_refuses_work()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create();
        session.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await session.CaptureSource.CaptureAsync(CancellationToken.None));
        Assert.Equal(0, transport.ChannelsOpened);
    }

    // --- tap -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Tap_sends_one_fixed_command_per_call_and_never_the_serial_in_it()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create(width: 20, height: 10);
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        transport.Commands.Clear();
        transport.Selected.Clear();

        await session.InputController.ClickAsync(new MatchPoint(3, 4), CancellationToken.None);
        await session.InputController.ClickAsync(new MatchPoint(19, 9), CancellationToken.None);

        Assert.Equal(["exec:input tap 3 4", "exec:input tap 19 9"], transport.Commands);
        Assert.Equal([Serial, Serial], transport.Selected);
        Assert.DoesNotContain(transport.Commands, c => c.Contains(Serial, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Tap_coordinates_are_formatted_with_the_invariant_culture()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create(width: 2000, height: 2000);
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        transport.Commands.Clear();
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
            await session.InputController.ClickAsync(new MatchPoint(1234, 56), CancellationToken.None);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }

        Assert.Equal(["exec:input tap 1234 56"], transport.Commands);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    [InlineData(12, 0)]
    [InlineData(0, 8)]
    [InlineData(int.MaxValue, int.MaxValue)]
    [InlineData(int.MinValue, 0)]
    public async Task Out_of_bounds_taps_are_rejected_and_never_clamped(int x, int y)
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create(width: 12, height: 8);
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        transport.Commands.Clear();

        AdbDeviceException e = await Fail(() => session.InputController.ClickAsync(new MatchPoint(x, y), CancellationToken.None));

        Assert.Equal(AdbDeviceFailure.InvalidCoordinates, e.Failure);
        Assert.Empty(transport.Commands);
    }

    [Fact]
    public async Task Tap_before_any_capture_is_rejected()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create();

        AdbDeviceException e = await Fail(() => session.InputController.ClickAsync(new MatchPoint(1, 1), CancellationToken.None));

        Assert.Equal(AdbDeviceFailure.NoFrameBounds, e.Failure);
        Assert.Equal(0, transport.ChannelsOpened);
    }

    [Fact]
    public async Task Tap_bounds_follow_the_latest_capture()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create(width: 12, height: 8);
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        byte[] bigger = PngBuilder.EncodeRgb(SyntheticImages.Pattern(2, 30, 20));
        transport.Output = c => c == "exec:screencap -p" ? bigger : [];

        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        await session.InputController.ClickAsync(new MatchPoint(29, 19), CancellationToken.None);

        Assert.Equal("exec:input tap 29 19", transport.Commands[^1]);
    }

    [Fact]
    public async Task Tap_on_an_unusable_device_fails_before_sending_and_is_not_marked_uncertain()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create();
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        transport.Commands.Clear();
        transport.DeviceList = $"{Serial}\toffline\n";

        AdbDeviceException e = await Fail(() => session.InputController.ClickAsync(new MatchPoint(1, 1), CancellationToken.None));

        Assert.Equal(AdbDeviceFailure.DeviceOffline, e.Failure);
        Assert.Empty(transport.Commands);
    }

    [Fact]
    public async Task Transport_failure_after_the_tap_was_sent_is_delivery_uncertain_and_is_not_retried()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create();
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        transport.Commands.Clear();
        transport.ReadFailure = (0, new IOException("connection reset"));

        AdbDeviceException e = await Fail(() => session.InputController.ClickAsync(new MatchPoint(1, 1), CancellationToken.None));

        Assert.Equal(AdbDeviceFailure.TapDeliveryUncertain, e.Failure);
        Assert.Contains("uncertain", e.Message);
        Assert.Single(transport.Commands);
        Assert.Equal(transport.ChannelsOpened, transport.ChannelsDisposed);
    }

    [Fact]
    public async Task Failure_while_sending_the_tap_request_is_delivery_uncertain()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create();
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        transport.Commands.Clear();
        transport.StartFailure = new IOException("broken pipe");

        AdbDeviceException e = await Fail(() => session.InputController.ClickAsync(new MatchPoint(1, 1), CancellationToken.None));

        Assert.Equal(AdbDeviceFailure.TapDeliveryUncertain, e.Failure);
        Assert.Single(transport.Commands);
    }

    [Fact]
    public async Task Unexpected_tap_output_is_reported_bounded_and_not_retried()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create();
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        transport.Commands.Clear();
        transport.Output = c => c.StartsWith("exec:input", StringComparison.Ordinal) ? System.Text.Encoding.UTF8.GetBytes("Error: bad\u0007 input\n") : [];

        AdbDeviceException e = await Fail(() => session.InputController.ClickAsync(new MatchPoint(1, 1), CancellationToken.None));

        Assert.Equal(AdbDeviceFailure.TapDeliveryUncertain, e.Failure);
        Assert.Contains("Error: bad  input", e.Message);
        Assert.Single(transport.Commands);
    }

    [Fact]
    public async Task Very_long_tap_output_does_not_grow_the_message()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create();
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        transport.Output = c => c.StartsWith("exec:input", StringComparison.Ordinal) ? new byte[10 * 1024 * 1024] : [];
        transport.ChunkSize = 64 * 1024;

        AdbDeviceException e = await Fail(() => session.InputController.ClickAsync(new MatchPoint(1, 1), CancellationToken.None));

        Assert.True(e.Message.Length < 400);
        Assert.True(transport.BytesServed < 1024 * 1024);
    }

    [Fact]
    public async Task Tap_timeout_after_send_is_delivery_uncertain()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create(timeout: TimeSpan.FromMilliseconds(150));
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        transport.Commands.Clear();
        transport.BlockStart = true;

        AdbDeviceException e = await Fail(() => session.InputController.ClickAsync(new MatchPoint(1, 1), CancellationToken.None));

        Assert.Equal(AdbDeviceFailure.TapDeliveryUncertain, e.Failure);
        Assert.Equal(transport.ChannelsOpened, transport.ChannelsDisposed);
    }

    [Fact]
    public async Task Tap_cancellation_after_send_surfaces_as_cancellation_and_closes_the_socket()
    {
        (AdbDeviceSession session, FakeAdbTransport transport, _) = Create();
        await session.CaptureSource.CaptureAsync(CancellationToken.None);
        transport.BlockReadAfter = transport.BytesServed;
        using var cts = new CancellationTokenSource();

        Task pending = session.InputController.ClickAsync(new MatchPoint(1, 1), cts.Token).AsTask();
        await transport.ReadBlocked.Task;
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        Assert.Equal(transport.ChannelsOpened, transport.ChannelsDisposed);
    }

    private static async ValueTask Discard<T>(ValueTask<T> task) => _ = await task;
}
