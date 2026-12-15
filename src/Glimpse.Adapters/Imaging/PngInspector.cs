using System.Buffers.Binary;

namespace Glimpse.Adapters.Imaging;

/// <summary>What the PNG header says about an image.</summary>
internal readonly record struct PngInfo(int Width, int Height, byte BitDepth, byte ColorType, bool Interlaced)
{
    /// <summary>Gray with alpha (4) or RGBA (6): these carry a per-pixel alpha channel.</summary>
    public bool HasAlphaChannel => ColorType is 4 or 6;
}

/// <summary>
/// Cheap, bounded PNG preflight. It is not a PNG decoder: it validates the signature, the IHDR chunk
/// (including its CRC), the image limits and the chunk boundaries, and it rejects animated PNG and PNGs
/// with a transparency chunk. The pixel stream is validated by the OpenCV decoder.
/// </summary>
internal static class PngInspector
{
    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private const uint IhdrType = 0x49484452;
    private const uint IdatType = 0x49444154;
    private const uint IendType = 0x49454E44;
    private const uint ActlType = 0x6163544C;
    private const uint FctlType = 0x6663544C;
    private const uint FdatType = 0x66644154;
    private const uint TrnsType = 0x74524E53;

    /// <exception cref="TemplateException">The data is not an acceptable PNG.</exception>
    public static PngInfo Inspect(ReadOnlySpan<byte> png)
    {
        if (png.Length > ImageMatchingOptions.MaxEncodedBytes)
        {
            throw new TemplateException($"PNG is larger than {ImageMatchingOptions.MaxEncodedBytes} bytes");
        }

        if (png.Length < Signature.Length || !png[..Signature.Length].SequenceEqual(Signature))
        {
            throw new TemplateException("not a PNG file (bad signature)");
        }

        // IHDR: 4 length + 4 type + 13 data + 4 CRC.
        const int ihdrChunkSize = 4 + 4 + 13 + 4;
        if (png.Length < Signature.Length + ihdrChunkSize)
        {
            throw new TemplateException("PNG is truncated before the end of the IHDR chunk");
        }

        ReadOnlySpan<byte> first = png.Slice(Signature.Length, ihdrChunkSize);
        if (BinaryPrimitives.ReadUInt32BigEndian(first) != 13 || BinaryPrimitives.ReadUInt32BigEndian(first[4..]) != IhdrType)
        {
            throw new TemplateException("PNG first chunk is not a 13-byte IHDR");
        }

        uint expectedCrc = BinaryPrimitives.ReadUInt32BigEndian(first[21..]);
        if (Crc32.Compute(first.Slice(4, 4 + 13)) != expectedCrc)
        {
            throw new TemplateException("PNG IHDR chunk has a bad CRC");
        }

        uint width = BinaryPrimitives.ReadUInt32BigEndian(first[8..]);
        uint height = BinaryPrimitives.ReadUInt32BigEndian(first[12..]);
        byte bitDepth = first[16];
        byte colorType = first[17];
        byte compression = first[18];
        byte filter = first[19];
        byte interlace = first[20];

        if (width == 0 || height == 0)
        {
            throw new TemplateException("PNG has a zero width or height");
        }

        if (width > ImageMatchingOptions.MaxDimension || height > ImageMatchingOptions.MaxDimension)
        {
            throw new TemplateException($"PNG is {width}x{height}; the limit is {ImageMatchingOptions.MaxDimension} per side");
        }

        if ((long)width * height > ImageMatchingOptions.MaxPixels)
        {
            throw new TemplateException($"PNG is {width}x{height}; the limit is {ImageMatchingOptions.MaxPixels} pixels");
        }

        if (!IsValidDepth(colorType, bitDepth) || compression != 0 || filter != 0 || interlace > 1)
        {
            throw new TemplateException("PNG IHDR has an invalid colour type, bit depth or method");
        }

        WalkChunks(png, Signature.Length + ihdrChunkSize);
        return new PngInfo((int)width, (int)height, bitDepth, colorType, interlace == 1);
    }

    private static bool IsValidDepth(byte colorType, byte bitDepth) => colorType switch
    {
        0 => bitDepth is 1 or 2 or 4 or 8 or 16,
        2 or 4 or 6 => bitDepth is 8 or 16,
        3 => bitDepth is 1 or 2 or 4 or 8,
        _ => false,
    };

    private static void WalkChunks(ReadOnlySpan<byte> png, int position)
    {
        bool sawData = false;
        while (true)
        {
            if (png.Length - position < 12)
            {
                throw new TemplateException("PNG is truncated: chunk header is incomplete or IEND is missing");
            }

            uint length = BinaryPrimitives.ReadUInt32BigEndian(png[position..]);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(png[(position + 4)..]);
            if (length > int.MaxValue || (long)length + 12 > png.Length - position)
            {
                throw new TemplateException("PNG is truncated or has a chunk that runs past the end of the file");
            }

            switch (type)
            {
                case ActlType or FctlType or FdatType:
                    throw new TemplateException("animated PNG (APNG) is not supported");
                case TrnsType:
                    throw new TemplateException("PNG transparency (tRNS) is not supported; templates must be opaque");
                case IhdrType:
                    throw new TemplateException("PNG has more than one IHDR chunk");
                case IdatType:
                    sawData = true;
                    break;
            }

            position += 12 + (int)length;
            if (type == IendType)
            {
                if (length != 0)
                {
                    throw new TemplateException("PNG IEND chunk is not empty");
                }

                if (!sawData)
                {
                    throw new TemplateException("PNG has no image data");
                }

                if (position != png.Length)
                {
                    throw new TemplateException("PNG has data after the IEND chunk");
                }

                return;
            }
        }
    }
}
