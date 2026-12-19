namespace Glimpse.Adapters.Android;

internal interface IAdbTransport
{
    IAdbChannel OpenChannel();
}

// One socket, one purpose. Disposing it aborts any pending call.
internal interface IAdbChannel : IDisposable
{
    ValueTask<string> ListDevicesAsync(CancellationToken cancellationToken);

    ValueTask SelectDeviceAsync(string serial, CancellationToken cancellationToken);

    ValueTask StartExecAsync(string command, CancellationToken cancellationToken);

    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken);
}
