using Glimpse.Core.Flows;

namespace Glimpse.Tests.Flows;

public class FlowAssetPathTests
{
    [Theory]
    [InlineData("a.png")]
    [InlineData("images/a.png")]
    [InlineData("deep/er/path/a b.png")]
    [InlineData("..a.png")]
    [InlineData("a..png")]
    [InlineData("a b.png")]
    [InlineData("a\u00a0b.png")]
    [InlineData("\u00e9\u65e5\u672c.png")]
    public void Valid_syntax_is_accepted(string path)
    {
        Assert.Null(FlowAssetPaths.ValidateSyntax(path));
    }

    [Theory]
    [InlineData("/etc/passwd", "rooted")]
    [InlineData("/a.png", "rooted")]
    [InlineData("//server/share/a.png", "rooted")]
    [InlineData("C:/a.png", "':'")]
    [InlineData("C:a.png", "':'")]
    [InlineData("a.png:stream", "':'")]
    [InlineData("images\\a.png", "backslash")]
    [InlineData("\\\\server\\share\\a.png", "backslash")]
    [InlineData("..", "'..'")]
    [InlineData("../a.png", "'..'")]
    [InlineData("images/../a.png", "'..'")]
    [InlineData("a/b/../../../a.png", "'..'")]
    [InlineData("images/..", "'..'")]
    [InlineData("./a.png", "'.'")]
    [InlineData("images/./a.png", "'.'")]
    [InlineData("images//a.png", "empty segment")]
    [InlineData("images/", "empty segment")]
    [InlineData("", "empty")]
    [InlineData("   ", "empty")]
    [InlineData("a\0b.png", "control")]
    [InlineData("a\nb.png", "control")]
    [InlineData("a\u001fb.png", "control")]
    [InlineData("a\u007fb.png", "control")]
    [InlineData("a\u0080b.png", "control")]
    [InlineData("a\u009fb.png", "control")]
    public void Unsafe_syntax_is_rejected(string path, string expected)
    {
        string? error = FlowAssetPaths.ValidateSyntax(path);

        Assert.NotNull(error);
        Assert.Contains(expected, error);
    }

    [Fact]
    public void Null_path_is_rejected()
    {
        Assert.NotNull(FlowAssetPaths.ValidateSyntax(null));
    }

    [Fact]
    public void Existing_asset_resolves_beneath_the_base_directory()
    {
        using var dir = new TempDirectory();
        // Path.Combine keeps the '/' in "images/a.png"; normalize so it matches the resolved path on Windows.
        string expected = Path.GetFullPath(dir.WriteFile("images/a.png"));

        string? full = FlowAssetPaths.TryResolve(dir.Path, "images/a.png", out string? error);

        Assert.Null(error);
        Assert.Equal(expected, full);
    }

    [Fact]
    public void Asset_resolves_when_the_base_directory_is_the_filesystem_root()
    {
        using var dir = new TempDirectory();
        string volumeRoot = Path.GetPathRoot(Path.GetFullPath(dir.Path))!;
        string relative = Path.GetRelativePath(volumeRoot, dir.WriteFile("images/a.png")).Replace('\\', '/');

        string? full = FlowAssetPaths.TryResolve(volumeRoot, relative, out string? error);

        Assert.Null(error);
        Assert.Equal(Path.Combine(dir.Path, "images", "a.png"), full);
    }

    [Fact]
    public void Missing_asset_is_rejected()
    {
        using var dir = new TempDirectory();

        Assert.Null(FlowAssetPaths.TryResolve(dir.Path, "images/missing.png", out string? error));
        Assert.Contains("does not exist", error);
    }

    [Fact]
    public void Directory_is_not_an_asset()
    {
        using var dir = new TempDirectory();
        Directory.CreateDirectory(dir.Combine("images"));

        Assert.Null(FlowAssetPaths.TryResolve(dir.Path, "images", out string? error));
        Assert.Contains("not a file", error);
    }

    [Fact]
    public void Traversal_to_a_real_file_outside_the_root_is_rejected()
    {
        using var dir = new TempDirectory();
        string root = dir.Combine("flows");
        Directory.CreateDirectory(root);
        dir.WriteFile("secret.png");

        Assert.Null(FlowAssetPaths.TryResolve(root, "../secret.png", out string? error));
        Assert.Contains("'..'", error);
    }

    [Fact]
    public void Sibling_directory_with_the_root_name_as_prefix_is_not_inside_the_root()
    {
        using var dir = new TempDirectory();
        string root = dir.Combine("flow");
        Directory.CreateDirectory(root);
        dir.WriteFile("flow-other/a.png");

        Assert.Null(FlowAssetPaths.TryResolve(root, "../flow-other/a.png", out _));
    }

    [Fact]
    public void Symlinked_file_pointing_outside_the_root_is_rejected()
    {
        using var dir = new TempDirectory();
        string root = dir.Combine("flows");
        Directory.CreateDirectory(root);
        string outside = dir.WriteFile("outside/secret.png");
        if (!TryCreateFileLink(Path.Combine(root, "link.png"), outside))
        {
            return; // Symlinks unavailable on this machine (for example, no Windows privilege).
        }

        Assert.Null(FlowAssetPaths.TryResolve(root, "link.png", out string? error));
        Assert.Contains("symbolic link", error);
    }

    [Fact]
    public void Symlinked_directory_component_is_rejected_even_when_it_stays_inside_the_root()
    {
        using var dir = new TempDirectory();
        string root = dir.Combine("flows");
        dir.WriteFile("flows/real/a.png");
        if (!TryCreateDirectoryLink(Path.Combine(root, "alias"), Path.Combine(root, "real")))
        {
            return;
        }

        Assert.Null(FlowAssetPaths.TryResolve(root, "alias/a.png", out string? error));
        Assert.Contains("symbolic link", error);
    }

    [Fact]
    public void Symlinked_directory_pointing_outside_the_root_is_rejected()
    {
        using var dir = new TempDirectory();
        string root = dir.Combine("flows");
        Directory.CreateDirectory(root);
        dir.WriteFile("outside/a.png");
        if (!TryCreateDirectoryLink(Path.Combine(root, "alias"), dir.Combine("outside")))
        {
            return;
        }

        Assert.Null(FlowAssetPaths.TryResolve(root, "alias/a.png", out string? error));
        Assert.Contains("symbolic link", error);
    }

    [Fact]
    public void Broken_symlink_is_rejected()
    {
        using var dir = new TempDirectory();
        if (!TryCreateFileLink(dir.Combine("dangling.png"), dir.Combine("nowhere.png")))
        {
            return;
        }

        Assert.Null(FlowAssetPaths.TryResolve(dir.Path, "dangling.png", out _));
    }

    [Fact]
    public void Base_directory_itself_may_be_reached_through_a_link()
    {
        using var dir = new TempDirectory();
        dir.WriteFile("real/a.png");
        if (!TryCreateDirectoryLink(dir.Combine("alias"), dir.Combine("real")))
        {
            return;
        }

        Assert.NotNull(FlowAssetPaths.TryResolve(dir.Combine("alias"), "a.png", out string? error));
        Assert.Null(error);
    }

    private static bool TryCreateFileLink(string link, string target)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static bool TryCreateDirectoryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
