namespace Glimpse.Adapters.Android;

public sealed record AdbSessionOptions
{
    public static readonly TimeSpan DefaultOperationTimeout = TimeSpan.FromSeconds(30);

    public TimeSpan OperationTimeout { get; init; } = DefaultOperationTimeout;

    internal void Validate()
    {
        if (OperationTimeout <= TimeSpan.Zero || OperationTimeout > TimeSpan.FromMilliseconds(int.MaxValue))
        {
            throw new ArgumentOutOfRangeException(nameof(OperationTimeout), "operation timeout must be positive and finite");
        }
    }
}
