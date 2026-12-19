namespace Glimpse.Adapters.Imaging;

// The colour mode and ProvisionalScales are provisional defaults, not final settings (docs/adr/0003).
public sealed record ImageMatchingOptions
{
    public const int MaxEncodedBytes = 8 * 1024 * 1024;

    public const int MaxDimension = 4096;

    public const long MaxPixels = 8_000_000;

    public const long DefaultCacheLimitBytes = 256L * 1024 * 1024;

    public static readonly IReadOnlyList<double> ProvisionalScales = [0.8, 0.9, 1.0, 1.1, 1.25];

    public long CacheLimitBytes { get; init; } = DefaultCacheLimitBytes;

    public IReadOnlyList<double> Scales { get; init; } = ProvisionalScales;

    public bool Grayscale { get; init; }

    internal void Validate()
    {
        if (CacheLimitBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(CacheLimitBytes), "cache limit must be positive");
        }

        if (Scales is null || Scales.Count == 0)
        {
            throw new ArgumentException("at least one scale is required", nameof(Scales));
        }

        foreach (double s in Scales)
        {
            if (!double.IsFinite(s) || s <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(Scales), s, "scales must be finite and positive");
            }
        }
    }
}
