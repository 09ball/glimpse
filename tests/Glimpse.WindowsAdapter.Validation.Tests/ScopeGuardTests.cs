using System.Text.RegularExpressions;

namespace Glimpse.WindowsAdapter.Validation.Tests;

public class ScopeGuardTests
{
    private static string RepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Glimpse.sln")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        return dir ?? throw new InvalidOperationException("Glimpse.sln not found");
    }

    private static IEnumerable<(string Path, string Text)> ToolSources() =>
        new[] { "Glimpse.WindowsAdapter.Validation", "Glimpse.WindowsAdapter.Validation.Worker" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(RepoRoot(), "tools", project), "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(path => (path, File.ReadAllText(path)));

    private static readonly Regex ForbiddenInput = new(
        @"SendInput|SetCursorPos|keybd_event|mouse_event|SetWindowsHookEx|IInputController|SendKeys|WindowsInputController|\bInputController\b|\bClickAsync\b");

    private static readonly Regex ForbiddenPixels = new(
        @"\.Pixels\b|WriteAllBytes|File\.Create|FileStream|System\.Drawing|\bBitmap\b|\.Save\(|WriteableBitmap|Avalonia\.Media\.Imaging|Avalonia\.Controls\.Image|\bnew\s+Image\b");

    [Fact]
    public void The_validation_tools_never_inject_mouse_or_keyboard_input_or_install_hooks()
    {
        Assert.All(ToolSources(), source => Assert.DoesNotMatch(ForbiddenInput, source.Text));
    }

    [Fact]
    public void The_validation_tools_never_persist_or_expose_pixels()
    {
        Assert.All(ToolSources(), source => Assert.DoesNotMatch(ForbiddenPixels, source.Text));
    }

    [Theory]
    [InlineData("var c = session.InputController;")]
    [InlineData("await session.InputController.ClickAsync(point);")]
    [InlineData("await controller.ClickAsync(x, y);")]
    [InlineData("IInputController input;")]
    [InlineData("new WindowsInputController()")]
    [InlineData("SendInput(1, ref i, size);")]
    public void The_input_guard_rejects_representative_input_access(string fragment)
    {
        Assert.Matches(ForbiddenInput, fragment);
    }

    [Theory]
    [InlineData("RegisterHotKey(hwnd, 1, 0, key);")]
    [InlineData("var capture = session.CaptureSource;")]
    [InlineData("// listens passively for the abort hotkey")]
    public void The_input_guard_allows_capture_and_passive_hotkey_listening(string fragment)
    {
        Assert.DoesNotMatch(ForbiddenInput, fragment);
    }

    [Theory]
    [InlineData("var bmp = new WriteableBitmap(size, dpi, format);")]
    [InlineData("using Avalonia.Media.Imaging;")]
    [InlineData("var img = new Image { Source = bmp };")]
    [InlineData("using Avalonia.Controls.Image;")]
    [InlineData("frame.Pixels")]
    [InlineData("File.WriteAllBytes(path, data);")]
    public void The_pixel_guard_rejects_representative_pixel_access_or_display(string fragment)
    {
        Assert.Matches(ForbiddenPixels, fragment);
    }

    [Theory]
    [InlineData("using Avalonia.Controls;")]
    [InlineData("var text = new TextBlock { Text = \"Capture\" };")]
    [InlineData("var size = frame.Width * frame.Height;")]
    public void The_pixel_guard_allows_ordinary_capture_ui(string fragment)
    {
        Assert.DoesNotMatch(ForbiddenPixels, fragment);
    }
}
