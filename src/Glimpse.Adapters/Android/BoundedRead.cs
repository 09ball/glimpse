namespace Glimpse.Adapters.Android;

internal static class BoundedRead
{
    // Returns null as soon as more than limit bytes arrive; allocation never exceeds limit + 1.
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
