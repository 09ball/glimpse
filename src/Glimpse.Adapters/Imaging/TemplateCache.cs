using OpenCvSharp;

namespace Glimpse.Adapters.Imaging;

/// <summary>
/// Per-run cache of decoded templates, keyed by canonical resolved path. The cap is hard: capacity is
/// reserved from the PNG header before decoding, the actual native allocation is verified before insertion,
/// and there is no eviction and no uncached fallback. A template that does not fit is an error.
/// </summary>
internal sealed class TemplateCache : IDisposable
{
    internal delegate Mat Decoder(byte[] snapshot, PngInfo info, bool grayscale);

    private readonly object _gate = new();
    private readonly Dictionary<string, Mat> _entries;
    private readonly long _limitBytes;
    private readonly bool _grayscale;
    private readonly Decoder _decode;
    private long _bytes;
    private bool _disposed;

    public TemplateCache(long limitBytes, bool grayscale, Decoder? decoder = null)
    {
        _limitBytes = limitBytes;
        _grayscale = grayscale;
        _decode = decoder ?? TemplateDecoder.Decode;
        _entries = new Dictionary<string, Mat>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    }

    /// <summary>Retained templates.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>Bytes retained by cached templates (reservations are always settled before a call returns).</summary>
    public long BytesUsed
    {
        get
        {
            lock (_gate)
            {
                return _bytes;
            }
        }
    }

    /// <summary>The cached Mats, for tests that check disposal.</summary>
    internal IReadOnlyList<Mat> Snapshot()
    {
        lock (_gate)
        {
            return [.. _entries.Values];
        }
    }

    public static string CanonicalPath(string path) => Path.GetFullPath(path);

    /// <summary>
    /// Returns the decoded template for <paramref name="path"/>, loading it on first use. The returned Mat is
    /// owned by the cache; the caller must not dispose it and must not use it after the cache is disposed.
    /// </summary>
    /// <exception cref="TemplateException">The template is invalid or unreadable.</exception>
    /// <exception cref="TemplateCacheLimitException">The template would exceed the cache limit.</exception>
    public Mat GetOrLoad(string path)
    {
        string key = CanonicalPath(path);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_entries.TryGetValue(key, out Mat? cached))
            {
                return cached;
            }

            byte[] snapshot = TemplateSnapshot.Read(key);
            PngInfo info = PngInspector.Inspect(snapshot);

            // Conservative reservation from the header, before any decoding.
            long predicted = checked((long)info.Width * info.Height * TemplateDecoder.Channels(_grayscale));
            if (predicted > _limitBytes - _bytes)
            {
                throw new TemplateCacheLimitException(
                    $"template needs {predicted} bytes but only {_limitBytes - _bytes} of the {_limitBytes}-byte cache remain");
            }

            _bytes += predicted;
            Mat? mat = null;
            try
            {
                mat = _decode(snapshot, info, _grayscale);
                long actual = checked((long)mat.Step() * mat.Rows);
                if (actual > predicted && actual - predicted > _limitBytes - _bytes)
                {
                    throw new TemplateCacheLimitException(
                        $"decoded template allocated {actual} bytes, more than the {predicted} reserved, and does not fit the cache");
                }

                _bytes += actual - predicted;
                _entries.Add(key, mat);
                return mat;
            }
            catch
            {
                // Nothing was inserted: release the reservation and the rejected native memory.
                if (!_entries.ContainsKey(key))
                {
                    mat?.Dispose();
                    _bytes -= predicted;
                }

                throw;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (Mat mat in _entries.Values)
            {
                mat.Dispose();
            }

            _entries.Clear();
            _bytes = 0;
        }
    }
}
