using Glimpse.Adapters.Imaging;
using Glimpse.Synthetic;
using OpenCvSharp;

namespace Glimpse.Adapters.Tests;

public sealed class TemplateCacheTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private string Png(string name, int w, int h, ulong seed = 1) =>
        _dir.Write(name, PngBuilder.EncodeRgb(SyntheticImages.Pattern(seed, w, h)));

    [Fact]
    public void Same_path_is_decoded_once_and_reused()
    {
        string path = Png("a.png", 20, 10);
        int decodes = 0;
        using var cache = new TemplateCache(1 << 20, false, (s, i, g) =>
        {
            decodes++;
            return TemplateDecoder.Decode(s, i, g);
        });

        Mat first = cache.GetOrLoad(path);
        Mat second = cache.GetOrLoad(path);
        Mat viaDotSegment = cache.GetOrLoad(Path.Combine(_dir.Path, ".", "a.png"));

        Assert.Same(first, second);
        Assert.Same(first, viaDotSegment);
        Assert.Equal(1, decodes);
        Assert.Equal(1, cache.Count);
        Assert.Equal(20 * 10 * 3, cache.BytesUsed);
    }

    [Fact]
    public void Separate_caches_do_not_share_templates()
    {
        string path = Png("a.png", 20, 10);
        using var one = new TemplateCache(1 << 20, false);
        using var two = new TemplateCache(1 << 20, false);

        Mat a = one.GetOrLoad(path);
        Mat b = two.GetOrLoad(path);

        Assert.NotSame(a, b);
        one.Dispose();
        Assert.True(a.IsDisposed);
        Assert.False(b.IsDisposed);
        Assert.Equal(20, b.Width); // still usable after the other run's cache is gone
    }

    [Fact]
    public void Over_the_cap_fails_before_decoding_and_changes_nothing()
    {
        string path = Png("big.png", 100, 100); // needs 30,000 bytes
        int decodes = 0;
        using var cache = new TemplateCache(29_999, false, (s, i, g) =>
        {
            decodes++;
            return TemplateDecoder.Decode(s, i, g);
        });

        Assert.Throws<TemplateCacheLimitException>(() => cache.GetOrLoad(path));
        Assert.Equal(0, decodes);
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.BytesUsed);
    }

    [Fact]
    public void Exactly_filling_the_cap_works_and_the_next_template_is_refused()
    {
        string a = Png("a.png", 100, 100); // 30,000
        string b = Png("b.png", 10, 10, 2); // 300
        using var cache = new TemplateCache(30_000, false);

        cache.GetOrLoad(a);
        Assert.Equal(30_000, cache.BytesUsed);
        Assert.Throws<TemplateCacheLimitException>(() => cache.GetOrLoad(b));
        Assert.Equal(30_000, cache.BytesUsed);
        Assert.Equal(1, cache.Count);
        Assert.Same(cache.GetOrLoad(a), cache.GetOrLoad(a)); // the retained one is still served, no eviction
    }

    [Fact]
    public void Grayscale_cache_uses_one_byte_per_pixel()
    {
        string path = Png("a.png", 100, 100);
        using var cache = new TemplateCache(10_000, grayscale: true);
        Mat mat = cache.GetOrLoad(path);
        Assert.Equal(1, mat.Channels());
        Assert.Equal(10_000, cache.BytesUsed);
    }

    [Fact]
    public void Actual_allocation_larger_than_reserved_is_checked_against_the_cap()
    {
        string path = Png("a.png", 10, 10); // reserves 300
        Mat? oversized = null;
        using var cache = new TemplateCache(1000, false, (s, i, g) =>
        {
            oversized = new Mat(40, 40, MatType.CV_8UC3, Scalar.All(0)); // 4,800 bytes: more than the whole cap
            return oversized;
        });

        Assert.Throws<TemplateCacheLimitException>(() => cache.GetOrLoad(path));
        Assert.True(oversized!.IsDisposed);
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.BytesUsed);
    }

    [Fact]
    public void Actual_allocation_that_still_fits_is_counted_exactly()
    {
        string path = Png("a.png", 10, 10); // reserves 300, decoder returns 400 bytes
        using var cache = new TemplateCache(500, false, (s, i, g) => new Mat(10, 40, MatType.CV_8UC1, Scalar.All(0)));

        cache.GetOrLoad(path);
        Assert.Equal(400, cache.BytesUsed);
    }

    [Fact]
    public void Actual_allocation_counts_row_padding()
    {
        string path = Png("a.png", 10, 10);
        // A submatrix keeps the parent's row step, so step * rows exceeds width * channels * rows.
        var parent = new Mat(10, 64, MatType.CV_8UC3, Scalar.All(0));
        using var cache = new TemplateCache(1000, false, (s, i, g) => parent.SubMat(0, 10, 0, 10));
        Assert.Throws<TemplateCacheLimitException>(() => cache.GetOrLoad(path)); // 10 rows x 192-byte step = 1,920 > 1,000
        parent.Dispose();
    }

    [Fact]
    public void Failed_decode_releases_the_reservation_and_the_candidate()
    {
        string path = _dir.Write("bad.png", PngBuilder.Assemble(
            PngBuilder.Ihdr(10, 10, 8, 2), PngBuilder.Chunk("IDAT", [1, 2, 3, 4, 5]), PngBuilder.Iend()));
        using var cache = new TemplateCache(1 << 20, false);

        Assert.Throws<TemplateException>(() => cache.GetOrLoad(path));
        Assert.Equal(0, cache.BytesUsed);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void Decoder_that_throws_an_unexpected_exception_still_releases_the_reservation()
    {
        string path = Png("a.png", 10, 10);
        using var cache = new TemplateCache(1 << 20, false, (s, i, g) => throw new InvalidOperationException("boom"));
        Assert.Throws<InvalidOperationException>(() => cache.GetOrLoad(path));
        Assert.Equal(0, cache.BytesUsed);
    }

    [Fact]
    public void Dispose_frees_every_cached_mat_and_blocks_further_use()
    {
        var cache = new TemplateCache(1 << 20, false);
        cache.GetOrLoad(Png("a.png", 10, 10));
        cache.GetOrLoad(Png("b.png", 12, 12, 2));
        IReadOnlyList<Mat> mats = cache.Snapshot();
        Assert.Equal(2, mats.Count);

        cache.Dispose();
        cache.Dispose(); // idempotent

        Assert.All(mats, m => Assert.True(m.IsDisposed));
        Assert.Equal(0, cache.BytesUsed);
        Assert.Throws<ObjectDisposedException>(() => cache.GetOrLoad(Path.Combine(_dir.Path, "a.png")));
    }

    [Fact]
    public void Missing_file_is_a_template_error()
    {
        using var cache = new TemplateCache(1 << 20, false);
        Assert.Throws<TemplateException>(() => cache.GetOrLoad(Path.Combine(_dir.Path, "missing.png")));
    }
}
