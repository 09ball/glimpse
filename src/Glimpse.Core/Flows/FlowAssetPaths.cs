namespace Glimpse.Core.Flows;

/// <summary>
/// Validates and resolves flow asset paths. Assets must live beneath the directory that
/// contains the flow file. Paths are written with forward slashes on every platform.
/// </summary>
/// <remarks>
/// Validation is point-in-time: a path (or a symlink) can change between validation and the
/// later read (TOCTOU). Race-resistant, handle-based access is deferred past M1.
/// </remarks>
public static class FlowAssetPaths
{
    /// <summary>Checks the path text only, without touching the file system. Returns an error or null.</summary>
    public static string? ValidateSyntax(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return "path is empty";
        }

        foreach (char c in relativePath)
        {
            if (char.IsControl(c))
            {
                return "path contains a control character";
            }
        }

        if (relativePath.Contains('\\'))
        {
            return "path contains a backslash; use '/' separators";
        }

        if (relativePath.Contains(':'))
        {
            return "path contains ':' (drive letters and stream names are not allowed)";
        }

        if (relativePath[0] == '/' || Path.IsPathRooted(relativePath))
        {
            return "path is rooted or absolute; use a path relative to the flow file";
        }

        foreach (string segment in relativePath.Split('/'))
        {
            if (segment.Length == 0)
            {
                return "path contains an empty segment";
            }

            if (segment == "..")
            {
                return "path contains a '..' segment";
            }

            if (segment == ".")
            {
                return "path contains a '.' segment";
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves <paramref name="relativePath"/> beneath <paramref name="baseDirectory"/> and checks that the
    /// asset exists as a regular file with no symlink or reparse-point components.
    /// </summary>
    /// <returns>The full path, or null with <paramref name="error"/> set.</returns>
    public static string? TryResolve(string baseDirectory, string? relativePath, out string? error)
    {
        error = ValidateSyntax(relativePath);
        if (error is not null)
        {
            return null;
        }

        // TrimEndingDirectorySeparator leaves a filesystem root ("/" or "C:\") intact.
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory));
        string full = Path.GetFullPath(relativePath!, root);

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        // A filesystem root ("/" or "C:\") already ends in a separator; do not add a second one.
        string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, comparison))
        {
            error = "path resolves outside the flow file's directory";
            return null;
        }

        string current = root;
        foreach (string segment in relativePath!.Split('/'))
        {
            current = Path.Combine(current, segment);

            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(current);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                error = "asset file does not exist";
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                error = $"asset path cannot be read: {e.Message}";
                return null;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0 || new FileInfo(current).LinkTarget is not null)
            {
                error = "path contains a symbolic link or reparse point";
                return null;
            }
        }

        if (!File.Exists(full))
        {
            error = "asset is not a file";
            return null;
        }

        return full;
    }
}
