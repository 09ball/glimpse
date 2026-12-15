using System.Net;
using AdvancedSharpAdbClient;
using AdvancedSharpAdbClient.Models;

namespace Glimpse.Adapters.Android;

/// <summary>
/// <see cref="IAdbTransport"/> over AdvancedSharpAdbClient protocol sockets to an already-running ADB server.
/// It never starts, stops or reconfigures the server and never runs the adb executable.
/// </summary>
internal sealed class AdvancedAdbTransport(EndPoint endPoint) : IAdbTransport
{
    public IAdbChannel OpenChannel() => new Channel(endPoint);

    private sealed class Channel(EndPoint endPoint) : IAdbChannel
    {
        private AdbSocket? _socket;

        public async ValueTask<string> ListDevicesAsync(CancellationToken cancellationToken)
        {
            AdbSocket socket = await ConnectAsync(cancellationToken).ConfigureAwait(false);
            await socket.SendAdbRequestAsync("host:devices", cancellationToken).ConfigureAwait(false);
            AdbResponse response = await socket.ReadAdbResponseAsync(cancellationToken).ConfigureAwait(false);
            if (!response.Okay)
            {
                throw new IOException($"ADB server refused the device list: {response.Message}");
            }

            return await socket.ReadStringAsync(cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask SelectDeviceAsync(string serial, CancellationToken cancellationToken)
        {
            AdbSocket socket = await ConnectAsync(cancellationToken).ConfigureAwait(false);
            await socket.SetDeviceAsync(new DeviceData { Serial = serial }, cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask StartExecAsync(string command, CancellationToken cancellationToken)
        {
            AdbSocket socket = _socket ?? throw new InvalidOperationException("no device selected");
            await socket.SendAdbRequestAsync(command, cancellationToken).ConfigureAwait(false);
            AdbResponse response = await socket.ReadAdbResponseAsync(cancellationToken).ConfigureAwait(false);
            if (!response.Okay)
            {
                throw new IOException($"ADB server refused the request: {response.Message}");
            }
        }

        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            AdbSocket socket = _socket ?? throw new InvalidOperationException("no device selected");
            return socket.ReadAsync(buffer, cancellationToken);
        }

        public void Dispose()
        {
            _socket?.Dispose();
            _socket = null;
        }

        private async ValueTask<AdbSocket> ConnectAsync(CancellationToken cancellationToken)
        {
            if (_socket is not null)
            {
                return _socket;
            }

            var tcp = new TcpSocket();
            try
            {
                await tcp.ConnectAsync(endPoint, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                tcp.Dispose();
                throw;
            }

            _socket = new AdbSocket(tcp);
            return _socket;
        }
    }
}
