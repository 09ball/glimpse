using Glimpse.Adapters.Imaging;
using Glimpse.Core.Running;
using Glimpse.Synthetic;
using OpenCvSharp;

namespace Glimpse.Adapters.Tests;

/// <summary>Template file reading, PNG decoding and the limits, end to end through the cache.</summary>
public sealed class TemplateLoadingTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static BgrImage Pattern(int w = 24, int h = 16) => SyntheticImages.Pattern(5, w, h);

    private Mat Load(byte[] png, bool grayscale = false, long cap = ImageMatchingOptions.DefaultCacheLimitBytes)
    {
        string path = _dir.Write(Guid.NewGuid().ToString("N") + ".png", png);
        using var cache = new TemplateCache(cap, grayscale);
        // Return a copy: the cache owns (and disposes) its Mat.
        return cache.GetOrLoad(path).Clone();
    }

    private TemplateException Rejected(byte[] png)
    {
        string path = _dir.Write(Guid.NewGuid().ToString("N") + ".png", png);
        using var cache = new TemplateCache(ImageMatchingOptions.DefaultCacheLimitBytes, false);
        TemplateException e = Assert.Throws<TemplateException>(() => cache.GetOrLoad(path));
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.BytesUsed);
        return e;
    }

    [Fact]
    public void Opaque_rgb_png_decodes_to_the_same_pixels()
    {
        BgrImage image = Pattern();
        using Mat mat = Load(PngBuilder.EncodeRgb(image));
        Assert.Equal(24, mat.Width);
        Assert.Equal(16, mat.Height);
        mat.GetArray(out Vec3b[] pixels);
        Assert.Equal(image.Pixels[0], pixels[0].Item0);
        Assert.Equal(image.Pixels[^1], pixels[^1].Item2);
    }

    [Fact]
    public void Grayscale_decode_gives_one_channel()
    {
        using Mat mat = Load(PngBuilder.EncodeRgb(Pattern()), grayscale: true);
        Assert.Equal(1, mat.Channels());
    }

    [Fact]
    public void Gray_png_decodes_in_both_modes()
    {
        byte[] png = PngBuilder.EncodeGray(8, 4, Enumerable.Range(0, 32).Select(i => (byte)(i * 7)).ToArray());
        using Mat color = Load(png);
        using Mat gray = Load(png, grayscale: true);
        Assert.Equal(3, color.Channels());
        Assert.Equal(1, gray.Channels());
    }

    [Fact]
    public void Opaque_rgba_png_is_accepted()
    {
        using Mat mat = Load(PngBuilder.EncodeRgba(Pattern(), alpha: 255));
        Assert.Equal(3, mat.Channels());
        Assert.Equal(24, mat.Width);
    }

    [Fact]
    public void Rgba_png_with_one_transparent_pixel_is_rejected()
    {
        Assert.Contains("alpha", Rejected(PngBuilder.EncodeRgba(Pattern(), alpha: 255, firstPixelAlpha: 254)).Message);
        Assert.Contains("alpha", Rejected(PngBuilder.EncodeRgba(Pattern(), alpha: 0)).Message);
    }

    [Fact]
    public void Gray_alpha_png_is_checked_for_opacity()
    {
        using Mat ok = Load(PngBuilder.EncodeGrayAlpha(6, 6, 100, 255));
        Assert.Equal(3, ok.Channels());
        Assert.Contains("alpha", Rejected(PngBuilder.EncodeGrayAlpha(6, 6, 100, 128)).Message);
    }

    [Fact]
    public void Sixteen_bit_rgba_png_is_checked_against_full_16_bit_opacity()
    {
        using Mat ok = Load(PngBuilder.EncodeRgba16(6, 6, 65535));
        Assert.Equal(MatType.CV_8U, ok.Depth());
        Assert.Contains("alpha", Rejected(PngBuilder.EncodeRgba16(6, 6, 65534)).Message);
    }

    [Fact]
    public void Apng_is_rejected_even_though_its_first_frame_is_a_valid_png()
    {
        byte[] ihdr = PngBuilder.Ihdr(2, 2, 8, 2);
        byte[] png = PngBuilder.Assemble(
            ihdr,
            PngBuilder.Chunk("acTL", new byte[8]),
            PngBuilder.Idat(new byte[2 * (1 + 6)]),
            PngBuilder.Iend());
        Assert.Contains("APNG", Rejected(png).Message);
    }

    [Fact]
    public void Truncated_pixel_data_is_a_template_error_not_a_no_match()
    {
        // Structurally complete chunks, but the zlib stream is cut short.
        byte[] good = PngBuilder.EncodeRgb(Pattern(64, 64));
        byte[] idat = PngBuilder.Chunk("IDAT", good.AsSpan(8 + 25 + 8, 20).ToArray());
        byte[] png = PngBuilder.Assemble(PngBuilder.Ihdr(64, 64, 8, 2), idat, PngBuilder.Iend());
        Rejected(png);
    }

    [Fact]
    public void Corrupt_critical_data_is_a_template_error()
    {
        byte[] png = PngBuilder.EncodeRgb(Pattern(64, 64));
        int idatCrc = png.Length - 12 - 4; // CRC of the last IDAT chunk, just before IEND
        png[idatCrc] ^= 0xFF;
        Rejected(png);

        byte[] garbage = PngBuilder.Assemble(
            PngBuilder.Ihdr(16, 16, 8, 2), PngBuilder.Chunk("IDAT", Enumerable.Range(0, 200).Select(i => (byte)(i * 31)).ToArray()), PngBuilder.Iend());
        Rejected(garbage);
    }

    [Fact]
    public void Pixel_stream_shorter_than_the_header_claims_is_rejected()
    {
        // Valid zlib stream, but it holds only 2 of the 4 declared rows.
        byte[] png = PngBuilder.Assemble(PngBuilder.Ihdr(4, 4, 8, 2), PngBuilder.Idat(new byte[2 * (1 + 12)]), PngBuilder.Iend());
        Rejected(png);
    }

    [Fact]
    public void Non_png_data_with_a_png_name_is_rejected()
    {
        Assert.Contains("signature", Rejected("not a png"u8.ToArray()).Message);
        Rejected([]);
    }

    // --- resource boundaries ---

    [Fact]
    public void Template_of_exactly_eight_mib_loads_and_one_byte_more_is_rejected_before_decoding()
    {
        byte[] baseline = PngBuilder.EncodeRgb(Pattern());
        byte[] exact = PngInspectorTests.PadTo(baseline, ImageMatchingOptions.MaxEncodedBytes);
        using Mat mat = Load(exact);
        Assert.Equal(24, mat.Width);

        string over = _dir.Write("over.png", PngInspectorTests.PadTo(baseline, ImageMatchingOptions.MaxEncodedBytes + 1));
        int decodes = 0;
        using var cache = new TemplateCache(1 << 30, false, (s, i, g) =>
        {
            decodes++;
            return TemplateDecoder.Decode(s, i, g);
        });
        Assert.Throws<TemplateException>(() => cache.GetOrLoad(over));
        Assert.Equal(0, decodes);
    }

    [Fact]
    public void A_much_larger_file_is_rejected_without_being_read_whole()
    {
        string path = Path.Combine(_dir.Path, "huge.png");
        using (FileStream fs = File.Create(path))
        {
            fs.SetLength(64L * 1024 * 1024); // sparse where supported
        }

        Assert.Throws<TemplateException>(() => TemplateSnapshot.Read(path));
    }

    [Fact]
    public void Snapshot_of_a_missing_or_directory_path_is_a_template_error()
    {
        Assert.Throws<TemplateException>(() => TemplateSnapshot.Read(Path.Combine(_dir.Path, "nope.png")));
        Assert.Throws<TemplateException>(() => TemplateSnapshot.Read(_dir.Path));
    }

    [Fact]
    public void Maximum_pixel_count_template_decodes_and_is_cached_at_its_exact_size()
    {
        // 4000 x 2000 = 8,000,000 pixels, flat colour so the file is tiny.
        byte[] png = FlatPng(4000, 2000);
        string path = _dir.Write("max.png", png);
        using var cache = new TemplateCache(ImageMatchingOptions.DefaultCacheLimitBytes, false);
        Mat mat = cache.GetOrLoad(path);
        Assert.Equal(4000, mat.Width);
        Assert.Equal(24_000_000, cache.BytesUsed);
    }

    [Fact]
    public void Maximum_dimension_template_decodes()
    {
        string path = _dir.Write("wide.png", FlatPng(4096, 1));
        using var cache = new TemplateCache(ImageMatchingOptions.DefaultCacheLimitBytes, false);
        Assert.Equal(4096, cache.GetOrLoad(path).Width);
    }

    [Fact]
    public void Over_limit_dimensions_are_rejected_before_decoding()
    {
        byte[] tooWide = PngBuilder.Assemble(PngBuilder.Ihdr(4097, 1, 8, 2), PngBuilder.Chunk("IDAT", [0]), PngBuilder.Iend());
        byte[] tooMany = PngBuilder.Assemble(PngBuilder.Ihdr(4000, 2001, 8, 2), PngBuilder.Chunk("IDAT", [0]), PngBuilder.Iend());
        int decodes = 0;
        using var cache = new TemplateCache(1L << 30, false, (s, i, g) =>
        {
            decodes++;
            return TemplateDecoder.Decode(s, i, g);
        });
        Assert.Throws<TemplateException>(() => cache.GetOrLoad(_dir.Write("a.png", tooWide)));
        Assert.Throws<TemplateException>(() => cache.GetOrLoad(_dir.Write("b.png", tooMany)));
        Assert.Equal(0, decodes);
    }

    [Fact]
    public void Header_that_lies_about_the_size_is_rejected()
    {
        // The IDAT holds an 8x8 image but the IHDR (with a correct CRC) says 16x16.
        byte[] real = PngBuilder.EncodeRgb(Pattern(8, 8));
        byte[] lying = PngBuilder.Assemble(PngBuilder.Ihdr(16, 16, 8, 2), real.AsSpan(8 + 25, real.Length - 8 - 25).ToArray());
        Rejected(lying);
    }

    private static byte[] FlatPng(int w, int h)
    {
        var rows = new byte[h * (1 + w * 3)];
        Array.Fill(rows, (byte)0x40);
        for (int y = 0; y < h; y++)
        {
            rows[y * (1 + w * 3)] = 0;
        }

        return PngBuilder.Encode(w, h, 8, 2, rows);
    }
}
