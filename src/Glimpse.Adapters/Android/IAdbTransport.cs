namespace Glimpse.Adapters.Android;

/// <summary>
/// The seam between the Android adapter and the ADB wire protocol. A transport creates one short-lived
/// <see cref="IAdbChannel"/> per operation (one protocol socket to the already-running ADB server). Tests
/// replace it with a fake; the real one is <see cref="AdvancedAdbTransport"/>.
/// </summary>
internal interface IAdbTransport
{
    /// <summary>Creates an unused channel. It does not touch the network until a method is called.</summary>
    IAdbChannel OpenChannel();
}

/// <summary>
/// One protocol socket. Use it for exactly one purpose: <see cref="ListDevicesAsync"/>, or
/// <see cref="SelectDeviceAsync"/> followed by <see cref="StartExecAsync"/> and <see cref="ReadAsync"/>.
/// Disposing it closes the socket and aborts any pending call (the session does this on cancellation or timeout).
/// </summary>
internal interface IAdbChannel : IDisposable
{
    /// <summary>Sends the host "devices" request and returns the reply: one "serial&lt;TAB&gt;state" line per device.</summary>
    ValueTask<string> ListDevicesAsync(CancellationToken cancellationToken);

    /// <summary>Selects the device by its exact serial (transport selection). Never sends the serial as a shell string.</summary>
    ValueTask SelectDeviceAsync(string serial, CancellationToken cancellationToken);

    /// <summary>Sends one raw "exec:" service request and waits for the server's OKAY. Output is then read with <see cref="ReadAsync"/>.</summary>
    ValueTask StartExecAsync(string command, CancellationToken cancellationToken);

    /// <summary>Reads raw bytes of the exec service. Returns 0 at end of stream.</summary>
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken);
}
