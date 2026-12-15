namespace Glimpse.Adapters.Android;

/// <summary>Reads an exec stream to its end into a buffer that never exceeds a limit plus one sentinel byte.</summary>
internal static class BoundedRead
{
    /// <summary>
    /// Reads until end of stream. Allocation never exceeds <paramref name="limit"/> + 1 bytes. Returns the exact
    /// bytes, or <see langword="null"/> as soon as more than <paramref name="limit"/> bytes have arrived (the data
    /// beyond the sentinel is never buffered).
    /// </summary>
    public static async ValueTask<byte[]?> ReadToEndAsync(IAdbChannel channel, int limit, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[Math.Min(64 * 1024, limit + 1)];
        int total = 0;
        while (true)
        {
            if (total == buffer.Length)
            {
                if (total > limit)
                {
                    return null;
                }

                Array.Resize(ref buffer, (int)Math.Min((long)buffer.Length * 2, limit + 1L));
            }

            int read = await channel.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false);
            if (read < 0 || read > buffer.Length - total)
            {
                throw new IOException("ADB transport returned an invalid read length");
            }

            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > limit)
            {
                return null;
            }
        }

        return total == buffer.Length ? buffer : buffer.AsSpan(0, total).ToArray();
    }
}
