namespace Glimpse.Adapters.Imaging;

/// <summary>Reads a template file once, from one handle, into a bounded in-memory snapshot.</summary>
internal static class TemplateSnapshot
{
    /// <summary>
    /// Reads at most <see cref="ImageMatchingOptions.MaxEncodedBytes"/> plus one sentinel byte.
    /// </summary>
    /// <exception cref="TemplateException">The file cannot be read or is too large.</exception>
    public static byte[] Read(string path)
    {
        const int limit = ImageMatchingOptions.MaxEncodedBytes;
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = RandomAccess.GetLength(handle);
            if (length > limit)
            {
                throw new TemplateException($"template is larger than {limit} bytes");
            }

            byte[] buffer = new byte[(int)Math.Min(length, limit) + 1];
            int total = 0;
            while (true)
            {
                if (total == buffer.Length)
                {
                    if (total > limit)
                    {
                        throw new TemplateException($"template is larger than {limit} bytes");
                    }

                    Array.Resize(ref buffer, (int)Math.Min((long)buffer.Length * 2, limit + 1L));
                }

                int read = RandomAccess.Read(handle, buffer.AsSpan(total), total);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }

            if (total > limit)
            {
                throw new TemplateException($"template is larger than {limit} bytes");
            }

            return total == buffer.Length ? buffer : buffer.AsSpan(0, total).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new TemplateException($"template cannot be read: {e.Message}", e);
        }
    }
}
