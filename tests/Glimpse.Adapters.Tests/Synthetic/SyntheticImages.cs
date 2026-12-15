using System.Buffers.Binary;
using System.IO.Compression;

namespace Glimpse.Synthetic;

/// <summary>
/// Deterministic synthetic images and a small PNG writer. Everything derives from a seed through SplitMix64, so
/// the bytes are identical on every machine and runtime. No external or third-party assets are used.
/// </summary>
internal sealed class SplitMix64(ulong seed)
{
    private ulong _state = seed;

    public ulong Next()
    {
        ulong z = _state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public int Next(int maxExclusive) => (int)(Next() % (ulong)maxExclusive);

    public double NextDouble() => (Next() >> 11) * (1.0 / (1UL << 53));
}

/// <summary>A BGR (3 bytes per pixel, tightly packed) raster.</summary>
internal sealed class BgrImage(int width, int height)
{
    public int Width { get; } = width;

    public int Height { get; } = height;

    public byte[] Pixels { get; } = new byte[width * height * 3];

    public void Paste(BgrImage source, int x, int y)
    {
        for (int row = 0; row < source.Height; row++)
        {
            Buffer.BlockCopy(source.Pixels, row * source.Width * 3, Pixels, ((y + row) * Width + x) * 3, source.Width * 3);
        }
    }
}

internal static class SyntheticImages
{
    /// <summary>
    /// A textured pattern: a smooth random colour field plus a few random rectangles. It is defined in normalized
    /// coordinates, so rendering it at another size gives a faithful resized version without resampling artefacts.
    /// </summary>
    public static BgrImage Pattern(ulong seed, int width, int height)
    {
        const int grid = 12;
        var rng = new SplitMix64(seed);
        var field = new double[grid, grid, 3];
        for (int gy = 0; gy < grid; gy++)
        {
            for (int gx = 0; gx < grid; gx++)
            {
                for (int c = 0; c < 3; c++)
                {
                    field[gy, gx, c] = rng.Next(256);
                }
            }
        }

        var rects = new (double X0, double Y0, double X1, double Y1, byte B, byte G, byte R)[6];
        for (int i = 0; i < rects.Length; i++)
        {
            double x0 = rng.NextDouble() * 0.7;
            double y0 = rng.NextDouble() * 0.7;
            rects[i] = (x0, y0, x0 + 0.1 + rng.NextDouble() * 0.2, y0 + 0.1 + rng.NextDouble() * 0.2,
                (byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256));
        }

        var image = new BgrImage(width, height);
        for (int y = 0; y < height; y++)
        {
            double v = (y + 0.5) / height;
            double fy = v * (grid - 1);
            int y0 = Math.Min((int)fy, grid - 2);
            double ty = fy - y0;
            for (int x = 0; x < width; x++)
            {
                double u = (x + 0.5) / width;
                double fx = u * (grid - 1);
                int x0 = Math.Min((int)fx, grid - 2);
                double tx = fx - x0;
                int o = (y * width + x) * 3;
                for (int c = 0; c < 3; c++)
                {
                    double top = field[y0, x0, c] * (1 - tx) + field[y0, x0 + 1, c] * tx;
                    double bottom = field[y0 + 1, x0, c] * (1 - tx) + field[y0 + 1, x0 + 1, c] * tx;
                    image.Pixels[o + c] = (byte)Math.Round(top * (1 - ty) + bottom * ty);
                }

                foreach (var r in rects)
                {
                    if (u >= r.X0 && u < r.X1 && v >= r.Y0 && v < r.Y1)
                    {
                        image.Pixels[o] = r.B;
                        image.Pixels[o + 1] = r.G;
                        image.Pixels[o + 2] = r.R;
                    }
                }
            }
        }

        return image;
    }

    /// <summary>Blocky random background: every <paramref name="cell"/>-pixel square has its own random colour.</summary>
    public static BgrImage Background(ulong seed, int width, int height, int cell = 8)
    {
        var rng = new SplitMix64(seed);
        int cols = (width + cell - 1) / cell;
        int rows = (height + cell - 1) / cell;
        var colors = new byte[rows * cols * 3];
        for (int i = 0; i < colors.Length; i++)
        {
            colors[i] = (byte)rng.Next(256);
        }

        var image = new BgrImage(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int src = ((y / cell) * cols + x / cell) * 3;
                int dst = (y * width + x) * 3;
                image.Pixels[dst] = colors[src];
                image.Pixels[dst + 1] = colors[src + 1];
                image.Pixels[dst + 2] = colors[src + 2];
            }
        }

        return image;
    }

    /// <summary>FNV-1a hash of the bytes, as 16 hex digits. Used to identify a generated corpus.</summary>
    public static string Hash(ReadOnlySpan<byte> data)
    {
        ulong h = 0xCBF29CE484222325UL;
        foreach (byte b in data)
        {
            h = (h ^ b) * 0x100000001B3UL;
        }

        return h.ToString("x16");
    }
}

/// <summary>Builds PNG files, including deliberately malformed ones for tests.</summary>
internal static class PngBuilder
{
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static byte[] Chunk(string type, ReadOnlySpan<byte> data)
    {
        var chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(chunk, (uint)data.Length);
        for (int i = 0; i < 4; i++)
        {
            chunk[4 + i] = (byte)type[i];
        }

        data.CopyTo(chunk.AsSpan(8));
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length), Crc(chunk.AsSpan(4, 4 + data.Length)));
        return chunk;
    }

    public static byte[] Ihdr(uint width, uint height, byte bitDepth, byte colorType, byte interlace = 0)
    {
        var data = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(data, width);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), height);
        data[8] = bitDepth;
        data[9] = colorType;
        data[12] = interlace;
        return Chunk("IHDR", data);
    }

    public static byte[] Idat(ReadOnlySpan<byte> scanlinesWithFilterBytes)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        {
            z.Write(scanlinesWithFilterBytes);
        }

        return Chunk("IDAT", ms.ToArray());
    }

    public static byte[] Assemble(params byte[][] parts)
    {
        using var ms = new MemoryStream();
        ms.Write(Signature);
        foreach (byte[] part in parts)
        {
            ms.Write(part);
        }

        return ms.ToArray();
    }

    public static byte[] Iend() => Chunk("IEND", []);

    /// <summary>An 8-bit RGB PNG of a BGR image.</summary>
    public static byte[] EncodeRgb(BgrImage image, params byte[][] extraChunksBeforeIdat) =>
        Encode(image.Width, image.Height, 8, 2, ToRows(image.Pixels, image.Width, image.Height, 3, (dst, src) =>
        {
            dst[0] = src[2];
            dst[1] = src[1];
            dst[2] = src[0];
        }), extraChunksBeforeIdat);

    /// <summary>An 8-bit RGBA PNG of a BGR image, with the given alpha for every pixel and an optional override for pixel 0.</summary>
    public static byte[] EncodeRgba(BgrImage image, byte alpha, byte? firstPixelAlpha = null)
    {
        var rgba = new byte[image.Width * image.Height * 4];
        for (int i = 0; i < image.Width * image.Height; i++)
        {
            rgba[i * 4] = image.Pixels[i * 3 + 2];
            rgba[i * 4 + 1] = image.Pixels[i * 3 + 1];
            rgba[i * 4 + 2] = image.Pixels[i * 3];
            rgba[i * 4 + 3] = alpha;
        }

        if (firstPixelAlpha is { } first)
        {
            rgba[3] = first;
        }

        return Encode(image.Width, image.Height, 8, 6, WithFilterBytes(rgba, image.Width * 4, image.Height));
    }

    /// <summary>An 8-bit gray+alpha PNG with a single gray level.</summary>
    public static byte[] EncodeGrayAlpha(int width, int height, byte gray, byte alpha)
    {
        var data = new byte[width * height * 2];
        for (int i = 0; i < width * height; i++)
        {
            data[i * 2] = gray;
            data[i * 2 + 1] = alpha;
        }

        return Encode(width, height, 8, 4, WithFilterBytes(data, width * 2, height));
    }

    /// <summary>A 16-bit RGBA PNG of one flat colour with the given 16-bit alpha.</summary>
    public static byte[] EncodeRgba16(int width, int height, ushort alpha)
    {
        var data = new byte[width * height * 8];
        for (int i = 0; i < width * height; i++)
        {
            for (int c = 0; c < 3; c++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(i * 8 + c * 2), (ushort)(1000 * (c + 1)));
            }

            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(i * 8 + 6), alpha);
        }

        return Encode(width, height, 16, 6, WithFilterBytes(data, width * 8, height));
    }

    public static byte[] EncodeGray(int width, int height, byte[] gray) =>
        Encode(width, height, 8, 0, WithFilterBytes(gray, width, height));

    public static byte[] Encode(int width, int height, byte bitDepth, byte colorType, byte[] filteredRows, params byte[][] extraChunksBeforeIdat) =>
        Assemble([Ihdr((uint)width, (uint)height, bitDepth, colorType), .. extraChunksBeforeIdat, Idat(filteredRows), Iend()]);

    private static byte[] ToRows(byte[] pixels, int width, int height, int bpp, Action<Span<byte>, ReadOnlySpan<byte>> convert)
    {
        var rows = new byte[height * (1 + width * bpp)];
        for (int y = 0; y < height; y++)
        {
            int dst = y * (1 + width * bpp);
            rows[dst] = 0;
            for (int x = 0; x < width; x++)
            {
                convert(rows.AsSpan(dst + 1 + x * bpp, bpp), pixels.AsSpan((y * width + x) * bpp, bpp));
            }
        }

        return rows;
    }

    private static byte[] WithFilterBytes(byte[] raw, int rowBytes, int height)
    {
        var rows = new byte[height * (1 + rowBytes)];
        for (int y = 0; y < height; y++)
        {
            Buffer.BlockCopy(raw, y * rowBytes, rows, y * (1 + rowBytes) + 1, rowBytes);
        }

        return rows;
    }

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte b in data)
        {
            c ^= b;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }
        }

        return c ^ 0xFFFFFFFFu;
    }
}
