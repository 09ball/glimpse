using System.Globalization;
using System.Net;
using System.Text;
using Glimpse.Core.Running;

namespace Glimpse.Adapters.Android;

/// <summary>
/// One explicitly named Android device behind an already-running ADB server. Capture and input share a session
/// so a tap can be checked against the bounds of the last captured frame (<see cref="IInputController.ClickAsync"/>
/// receives no screen size). Every operation addresses the configured serial and nothing else: there is no
/// auto-selection and no fallback to another device. Each operation opens its own short-lived protocol socket to
/// the ADB server; the session never starts, stops or reconfigures the server and never runs the adb executable.
/// </summary>
/// <remarks>
/// Only the default display is captured and no coordinate is transformed. The display orientation and resolution
/// must not change between a capture and the tap that uses its coordinates. The session does not retry.
/// </remarks>
public sealed class AdbDeviceSession : IDisposable
{
    private const int MaxSerialLength = 128;
    private const int MaxDiagnosticBytes = 512;
    private const int MaxDeviceListBytes = 64 * 1024;

    private readonly IAdbTransport _transport;
    private readonly AdbSessionOptions _options;
    private readonly object _boundsLock = new();
    private (int Width, int Height)? _bounds;
    private bool _disposed;

    /// <summary>Connects (per operation) to the ADB server at <paramref name="adbServerEndPoint"/>, by default 127.0.0.1:5037.</summary>
    /// <param name="serial">The exact device serial the host supplies. Required.</param>
    public AdbDeviceSession(string serial, EndPoint? adbServerEndPoint = null, AdbSessionOptions? options = null)
        : this(serial, new AdvancedAdbTransport(adbServerEndPoint ?? new IPEndPoint(IPAddress.Loopback, 5037)), options)
    {
    }

    internal AdbDeviceSession(string serial, IAdbTransport transport, AdbSessionOptions? options = null)
    {
        ValidateSerial(serial);
        _options = options ?? new AdbSessionOptions();
        _options.Validate();
        Serial = serial;
        _transport = transport;
    }

    /// <summary>The exact device serial every operation addresses.</summary>
    public string Serial { get; }

    /// <summary>The capture source for this session.</summary>
    public ICaptureSource CaptureSource => new AdbCaptureSource(this);

    /// <summary>The input controller for this session.</summary>
    public IInputController InputController => new AdbInputController(this);

    public void Dispose() => _disposed = true;

    internal async ValueTask<Frame> CaptureAsync(CancellationToken cancellationToken)
    {
        return await RunAsync(async (channel, token, _) =>
        {
            await SelectDeviceAsync(channel, token).ConfigureAwait(false);
            await channel.StartExecAsync("exec:screencap -p", token).ConfigureAwait(false);
            byte[]? png = await BoundedRead.ReadToEndAsync(channel, ScreenshotLimits.MaxEncodedBytes, token).ConfigureAwait(false);
            if (png is null)
            {
                throw new AdbDeviceException(
                    AdbDeviceFailure.InvalidScreenshot,
                    $"screenshot is larger than {ScreenshotLimits.MaxEncodedBytes} bytes");
            }

            (int width, int height) = ScreenshotPng.Inspect(png);
            Frame frame = ScreenshotDecoder.Decode(png, width, height);
            lock (_boundsLock)
            {
                _bounds = (frame.Width, frame.Height);
            }

            return frame;
        }, tapStage: null, cancellationToken).ConfigureAwait(false);
    }

    internal async ValueTask TapAsync(MatchPoint point, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        (int Width, int Height)? bounds;
        lock (_boundsLock)
        {
            bounds = _bounds;
        }

        if (bounds is not { } size)
        {
            throw new AdbDeviceException(AdbDeviceFailure.NoFrameBounds, "no frame has been captured yet, so the tap bounds are unknown");
        }

        if (point.X < 0 || point.Y < 0 || point.X >= size.Width || point.Y >= size.Height)
        {
            throw new AdbDeviceException(
                AdbDeviceFailure.InvalidCoordinates,
                $"tap ({point.X}, {point.Y}) is outside the last captured frame {size.Width}x{size.Height}");
        }

        // Fixed service structure: only two validated integers, in invariant culture. The serial is never part of it.
        string command = string.Create(CultureInfo.InvariantCulture, $"exec:input tap {point.X} {point.Y}");
        var stage = new TapStage();
        await RunAsync(async (channel, token, tap) =>
        {
            await SelectDeviceAsync(channel, token).ConfigureAwait(false);
            tap!.Sent = true;
            await channel.StartExecAsync(command, token).ConfigureAwait(false);
            byte[]? output = await BoundedRead.ReadToEndAsync(channel, MaxDiagnosticBytes, token).ConfigureAwait(false);
            if (output is null || !IsBlank(output))
            {
                string text = output is null ? "(output too long)" : Describe(output);
                throw new AdbDeviceException(
                    AdbDeviceFailure.TapDeliveryUncertain,
                    $"input tap produced unexpected output, so delivery is uncertain and the tap was not retried: {text}");
            }

            return 0;
        }, stage, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<T> RunAsync<T>(
        Func<IAdbChannel, CancellationToken, TapStage?, ValueTask<T>> operation,
        TapStage? tapStage,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(_options.OperationTimeout);
        using IAdbChannel channel = _transport.OpenChannel();

        // Closing only this operation's socket aborts a pending read or write; the ADB server is untouched.
        using CancellationTokenRegistration abort = linked.Token.Register(static state => ((IAdbChannel)state!).Dispose(), channel);
        try
        {
            await CheckDeviceAsync(linked.Token).ConfigureAwait(false);
            return await operation(channel, linked.Token, tapStage).ConfigureAwait(false);
        }
        catch (AdbDeviceException) when (!(cancellationToken.IsCancellationRequested || linked.IsCancellationRequested))
        {
            throw;
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // A cancelled tap cannot guarantee that no tap occurred once it was sent.
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception e) when (linked.IsCancellationRequested)
        {
            throw new AdbDeviceException(
                tapStage is { Sent: true } ? AdbDeviceFailure.TapDeliveryUncertain : AdbDeviceFailure.Timeout,
                tapStage is { Sent: true }
                    ? $"tap timed out after {_options.OperationTimeout.TotalSeconds:0.##} s; delivery is uncertain and the tap was not retried"
                    : $"ADB operation timed out after {_options.OperationTimeout.TotalSeconds:0.##} s",
                e);
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or ObjectDisposedException
            or InvalidOperationException or AdvancedSharpAdbClient.Exceptions.AdbException or NotSupportedException)
        {
            throw new AdbDeviceException(
                tapStage is { Sent: true } ? AdbDeviceFailure.TapDeliveryUncertain : AdbDeviceFailure.TransportFailed,
                tapStage is { Sent: true }
                    ? $"connection to the ADB server failed after the tap was sent; delivery is uncertain and the tap was not retried: {e.Message}"
                    : $"ADB transport failed: {e.Message}",
                e);
        }
    }

    /// <summary>Lists devices and requires the exact serial to be present exactly once and online.</summary>
    private async ValueTask CheckDeviceAsync(CancellationToken cancellationToken)
    {
        using IAdbChannel list = _transport.OpenChannel();
        using CancellationTokenRegistration abort = cancellationToken.Register(static state => ((IAdbChannel)state!).Dispose(), list);
        string text;
        try
        {
            text = await list.ListDevicesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested
            && e is IOException or System.Net.Sockets.SocketException or ObjectDisposedException
                or InvalidOperationException or AdvancedSharpAdbClient.Exceptions.AdbException)
        {
            throw new AdbDeviceException(AdbDeviceFailure.TransportFailed, $"cannot list devices from the ADB server: {e.Message}", e);
        }

        if (text.Length > MaxDeviceListBytes)
        {
            throw new AdbDeviceException(AdbDeviceFailure.TransportFailed, "ADB device list is unreasonably large");
        }

        string? state = null;
        int matches = 0;
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.TrimEnd('\r').Split('\t', 2);
            if (parts.Length == 2 && string.Equals(parts[0], Serial, StringComparison.Ordinal))
            {
                matches++;
                state = parts[1].Trim();
            }
        }

        if (matches == 0)
        {
            throw new AdbDeviceException(AdbDeviceFailure.DeviceNotFound, $"device '{Serial}' is not connected to the ADB server");
        }

        if (matches > 1)
        {
            throw new AdbDeviceException(AdbDeviceFailure.DeviceUnavailable, $"device '{Serial}' is listed more than once");
        }

        switch (state)
        {
            case "device":
                return;
            case "offline" or "connecting":
                throw new AdbDeviceException(AdbDeviceFailure.DeviceOffline, $"device '{Serial}' is offline");
            case "unauthorized" or "authorizing":
                throw new AdbDeviceException(AdbDeviceFailure.DeviceUnauthorized, $"device '{Serial}' is unauthorized; accept the debugging prompt on the device");
            default:
                throw new AdbDeviceException(AdbDeviceFailure.DeviceUnavailable, $"device '{Serial}' is in state '{Sanitize(state ?? string.Empty)}' and cannot serve requests");
        }
    }

    private async ValueTask SelectDeviceAsync(IAdbChannel channel, CancellationToken cancellationToken)
    {
        try
        {
            await channel.SelectDeviceAsync(Serial, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested
            && e is IOException or System.Net.Sockets.SocketException or ObjectDisposedException
                or InvalidOperationException or AdvancedSharpAdbClient.Exceptions.AdbException)
        {
            throw new AdbDeviceException(AdbDeviceFailure.DeviceNotFound, $"device '{Serial}' could not be selected: {e.Message}", e);
        }
    }

    private static void ValidateSerial(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial))
        {
            throw new AdbDeviceException(AdbDeviceFailure.InvalidSerial, "a device serial is required; Glimpse never picks a device automatically");
        }

        if (serial.Length > MaxSerialLength || serial.Any(c => c <= ' ' || c > '~'))
        {
            throw new AdbDeviceException(AdbDeviceFailure.InvalidSerial, "the device serial must be printable ASCII without spaces, at most 128 characters");
        }
    }

    private static bool IsBlank(byte[] bytes) => bytes.All(b => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n');

    private static string Describe(byte[] bytes) => Sanitize(Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, MaxDiagnosticBytes)));

    private static string Sanitize(string text)
    {
        var sb = new StringBuilder(Math.Min(text.Length, MaxDiagnosticBytes));
        foreach (char c in text.Length > MaxDiagnosticBytes ? text[..MaxDiagnosticBytes] : text)
        {
            sb.Append(char.IsControl(c) ? ' ' : c);
        }

        return sb.ToString().Trim();
    }

    /// <summary>Whether the tap request has started to be sent; after that, delivery is uncertain on any failure.</summary>
    internal sealed class TapStage
    {
        public bool Sent { get; set; }
    }
}

/// <summary>Captures the default display of one ADB device as a packed BGR frame.</summary>
public sealed class AdbCaptureSource(AdbDeviceSession session) : ICaptureSource
{
    public ValueTask<Frame> CaptureAsync(CancellationToken cancellationToken) => session.CaptureAsync(cancellationToken);
}

/// <summary>Sends exactly one tap per <see cref="ClickAsync"/> call to one ADB device. Never retries.</summary>
public sealed class AdbInputController(AdbDeviceSession session) : IInputController
{
    public ValueTask ClickAsync(MatchPoint point, CancellationToken cancellationToken) => session.TapAsync(point, cancellationToken);
}
