namespace Glimpse.Adapters.Android;

/// <summary>
/// Approved limits for one device screenshot. They are separate from, and larger than, the template limits in
/// <see cref="Imaging.ImageMatchingOptions"/>, which stay unchanged.
/// </summary>
public static class ScreenshotLimits
{
    /// <summary>Largest encoded PNG that is accepted: 32 MiB.</summary>
    public const int MaxEncodedBytes = 32 * 1024 * 1024;

    /// <summary>Largest width or height: 8192 pixels.</summary>
    public const int MaxDimension = 8192;

    /// <summary>Largest pixel count: 32 megapixels (32,000,000).</summary>
    public const long MaxPixels = 32_000_000;
}
