namespace Glimpse.Adapters.Android;

/// <summary>Adapter-level settings of an <see cref="AdbDeviceSession"/>. These are not Flow fields.</summary>
public sealed record AdbSessionOptions
{
    /// <summary>
    /// Default per-operation safety timeout: 30 seconds, the same as the default <c>stepTimeoutMs</c>. A capture or a
    /// tap normally takes well under a second; this only bounds a stalled connection so no operation can hang
    /// forever. It does not change step or search deadlines, which the runner owns.
    /// </summary>
    public static readonly TimeSpan DefaultOperationTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Safety timeout for one capture or one tap. Must be positive and finite.</summary>
    public TimeSpan OperationTimeout { get; init; } = DefaultOperationTimeout;

    internal void Validate()
    {
        if (OperationTimeout <= TimeSpan.Zero || OperationTimeout > TimeSpan.FromMilliseconds(int.MaxValue))
        {
            throw new ArgumentOutOfRangeException(nameof(OperationTimeout), "operation timeout must be positive and finite");
        }
    }
}
