using System.Buffers.Binary;
using Glimpse.Adapters.Imaging;
using Glimpse.Synthetic;

namespace Glimpse.Adapters.Tests;

public sealed class PngInspectorTests
{
    private static byte[] Valid(int w = 4, int h = 3) =>
        PngBuilder.EncodeRgb(SyntheticImages.Pattern(1, w, h));

    private static TemplateException Rejects(byte[] png) =>
        Assert.Throws<TemplateException>(() => PngInspector.Inspect(png));

    /// <summary>A structurally valid PNG whose pixel data is junk: enough for the header-level preflight.</summary>
    private static byte[] HeaderOnly(uint w, uint h, byte depth = 8, byte color = 2, params byte[][] extra) =>
        PngBuilder.Assemble([PngBuilder.Ihdr(w, h, depth, color), .. extra, PngBuilder.Chunk("IDAT", new byte[] { 1, 2, 3 }), PngBuilder.Iend()]);

    [Fact]
    public void Valid_png_reports_header_values()
    {
        PngInfo info = PngInspector.Inspect(Valid(7, 5));
        Assert.Equal(7, info.Width);
        Assert.Equal(5, info.Height);
        Assert.Equal(8, info.BitDepth);
        Assert.Equal(2, info.ColorType);
        Assert.False(info.HasAlphaChannel);
    }

    [Fact]
    public void Bad_signature_is_rejected()
    {
        byte[] png = Valid();
        png[1] = (byte)'X';
        Assert.Contains("signature", Rejects(png).Message);
        Rejects([]);
        Rejects([0x89, 0x50]);
    }

    [Fact]
    public void Truncated_inside_ihdr_is_rejected() => Rejects(Valid().AsSpan(0, 8 + 20).ToArray());

    [Fact]
    public void First_chunk_must_be_a_13_byte_ihdr()
    {
        byte[] notIhdr = PngBuilder.Assemble(PngBuilder.Chunk("IDAT", new byte[13]), PngBuilder.Iend());
        Assert.Contains("IHDR", Rejects(notIhdr).Message);

        byte[] wrongLength = PngBuilder.Assemble(PngBuilder.Chunk("IHDR", new byte[14]), PngBuilder.Iend());
        Assert.Contains("IHDR", Rejects(wrongLength).Message);
    }

    [Fact]
    public void Ihdr_crc_is_checked()
    {
        byte[] png = Valid();
        png[8 + 8 + 13] ^= 0xFF; // first byte of the IHDR CRC
        Assert.Contains("CRC", Rejects(png).Message);

        byte[] dataFlipped = Valid();
        dataFlipped[8 + 8 + 3] ^= 0x01; // width changes, CRC no longer matches
        Assert.Contains("CRC", Rejects(dataFlipped).Message);
    }

    [Fact]
    public void Zero_width_or_height_is_rejected()
    {
        Assert.Contains("zero", Rejects(HeaderOnly(0, 5)).Message);
        Assert.Contains("zero", Rejects(HeaderOnly(5, 0)).Message);
    }

    [Theory]
    [InlineData(4096u, 1u, true)]
    [InlineData(4097u, 1u, false)]
    [InlineData(1u, 4096u, true)]
    [InlineData(1u, 4097u, false)]
    [InlineData(0xFFFFFFFFu, 1u, false)]
    [InlineData(4000u, 2000u, true)] // exactly 8,000,000 pixels
    [InlineData(4000u, 2001u, false)]
    [InlineData(4096u, 1953u, true)] // 7,999,488
    [InlineData(4096u, 1954u, false)] // 8,003,584
    public void Dimension_and_pixel_limits(uint w, uint h, bool accepted)
    {
        byte[] png = HeaderOnly(w, h);
        if (accepted)
        {
            Assert.Equal((int)w, PngInspector.Inspect(png).Width);
        }
        else
        {
            Rejects(png);
        }
    }

    [Theory]
    [InlineData(8, 1)] // invalid colour type
    [InlineData(8, 5)]
    [InlineData(4, 2)] // invalid depth for the colour type
    [InlineData(16, 3)]
    [InlineData(2, 6)]
    public void Invalid_color_type_or_depth_is_rejected(byte depth, byte color) => Rejects(HeaderOnly(2, 2, depth, color));

    [Fact]
    public void Apng_chunks_are_rejected()
    {
        Assert.Contains("APNG", Rejects(HeaderOnly(2, 2, 8, 2, PngBuilder.Chunk("acTL", new byte[8]))).Message);
        Assert.Contains("APNG", Rejects(HeaderOnly(2, 2, 8, 2, PngBuilder.Chunk("fcTL", new byte[26]))).Message);
    }

    [Fact]
    public void Transparency_chunk_is_rejected() =>
        Assert.Contains("tRNS", Rejects(HeaderOnly(2, 2, 8, 2, PngBuilder.Chunk("tRNS", new byte[6]))).Message);

    [Fact]
    public void Truncated_or_malformed_chunk_boundaries_are_rejected()
    {
        byte[] png = Valid(20, 20);
        Rejects(png.AsSpan(0, png.Length - 1).ToArray()); // IEND CRC cut
        Rejects(png.AsSpan(0, 8 + 25 + 10).ToArray()); // cut inside the IDAT header/data
        Rejects(png.AsSpan(0, 8 + 25).ToArray()); // nothing after IHDR

        byte[] huge = HeaderOnly(2, 2);
        BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(8 + 25), 0xFFFFFFF0u); // chunk length far past the end
        Rejects(huge);
    }

    [Fact]
    public void Missing_iend_data_or_trailing_bytes_are_rejected()
    {
        byte[] noIend = PngBuilder.Assemble(PngBuilder.Ihdr(2, 2, 8, 2), PngBuilder.Chunk("IDAT", new byte[3]));
        Rejects(noIend);

        byte[] noData = PngBuilder.Assemble(PngBuilder.Ihdr(2, 2, 8, 2), PngBuilder.Iend());
        Assert.Contains("no image data", Rejects(noData).Message);

        byte[] trailing = [.. Valid(), 0];
        Assert.Contains("after the IEND", Rejects(trailing).Message);
    }

    [Fact]
    public void Encoded_size_limit_is_exactly_eight_mib()
    {
        // Pad a valid PNG with an ancillary text chunk so the file is exactly the limit, then one byte more.
        byte[] baseline = Valid();
        byte[] padded = PadTo(baseline, ImageMatchingOptions.MaxEncodedBytes);
        Assert.Equal(ImageMatchingOptions.MaxEncodedBytes, padded.Length);
        Assert.Equal(4, PngInspector.Inspect(padded).Width);

        byte[] over = PadTo(baseline, ImageMatchingOptions.MaxEncodedBytes + 1);
        Assert.Equal(ImageMatchingOptions.MaxEncodedBytes + 1, over.Length);
        Assert.Contains("larger", Rejects(over).Message);
    }

    /// <summary>Inserts a tEXt chunk before IEND so the total length is exactly <paramref name="size"/>.</summary>
    internal static byte[] PadTo(byte[] png, int size)
    {
        int iendStart = png.Length - 12;
        int payload = size - png.Length - 12;
        byte[] text = PngBuilder.Chunk("tEXt", new byte[payload]);
        return [.. png.AsSpan(0, iendStart), .. text, .. png.AsSpan(iendStart)];
    }
}
