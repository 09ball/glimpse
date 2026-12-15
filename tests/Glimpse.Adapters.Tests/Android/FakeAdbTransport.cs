using Glimpse.Adapters.Android;

namespace Glimpse.Adapters.Tests.Android;

/// <summary>
/// In-memory ADB transport. It never opens a socket, starts an adb process or talks to a device. Blocking calls
/// complete only when the channel is disposed, like a real socket that is closed to abort a pending read.
/// </summary>
internal sealed class FakeAdbTransport : IAdbTransport
{
    private readonly object _gate = new();

    public string DeviceList { get; set; } = "";

    public List<string> Selected { get; } = [];

    public List<string> Commands { get; } = [];

    public int ChannelsOpened { get; private set; }

    public int ChannelsDisposed { get; private set; }

    public long BytesServed { get; private set; }

    /// <summary>Bytes the exec service returns, per command.</summary>
    public Func<string, byte[]> Output { get; set; } = _ => [];

    public int ChunkSize { get; set; } = 4096;

    public Exception? ListFailure { get; set; }

    public Exception? SelectFailure { get; set; }

    public Exception? StartFailure { get; set; }

    /// <summary>Fail a read with this exception once this many bytes have been served.</summary>
    public (long After, Exception Failure)? ReadFailure { get; set; }

    public bool BlockStart { get; set; }

    /// <summary>Block the read of any tap ("exec:input") request.</summary>
    public bool BlockTapRead { get; set; }

    /// <summary>Block a read once this many bytes have been served.</summary>
    public long? BlockReadAfter { get; set; }

    public TaskCompletionSource ReadBlocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IAdbChannel OpenChannel()
    {
        lock (_gate)
        {
            ChannelsOpened++;
        }

        return new Channel(this);
    }

    private sealed class Channel(FakeAdbTransport owner) : IAdbChannel
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private string _command = "";
        private byte[] _output = [];
        private int _position;
        private bool _disposed;

        public ValueTask<string> ListDevicesAsync(CancellationToken cancellationToken)
        {
            Check();
            return owner.ListFailure is { } failure ? throw failure : ValueTask.FromResult(owner.DeviceList);
        }

        public ValueTask SelectDeviceAsync(string serial, CancellationToken cancellationToken)
        {
            Check();
            lock (owner._gate)
            {
                owner.Selected.Add(serial);
            }

            return owner.SelectFailure is { } failure ? throw failure : ValueTask.CompletedTask;
        }

        public async ValueTask StartExecAsync(string command, CancellationToken cancellationToken)
        {
            Check();
            _command = command;
            lock (owner._gate)
            {
                owner.Commands.Add(command);
            }

            if (owner.StartFailure is { } failure)
            {
                throw failure;
            }

            if (owner.BlockStart)
            {
                await _closed.Task;
            }

            _output = owner.Output(command);
        }

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            Check();
            if (owner.ReadFailure is { } rf && owner.BytesServed >= rf.After)
            {
                throw rf.Failure;
            }

            if (owner.BlockTapRead && _command.StartsWith("exec:input", StringComparison.Ordinal))
            {
                owner.ReadBlocked.TrySetResult();
                await _closed.Task;
            }

            if (owner.BlockReadAfter is { } after && owner.BytesServed >= after)
            {
                owner.ReadBlocked.TrySetResult();
                await _closed.Task;
            }

            int count = Math.Min(Math.Min(buffer.Length, owner.ChunkSize), _output.Length - _position);
            _output.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            lock (owner._gate)
            {
                owner.BytesServed += count;
            }

            return count;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            lock (owner._gate)
            {
                owner.ChannelsDisposed++;
            }

            _closed.TrySetException(new ObjectDisposedException("socket"));
        }

        private void Check() => ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
