using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;

namespace Glimpse.WindowsAdapter.Validation;

public sealed class App : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var launcher = new ProcessWorkerLauncher();
            var controller = new CaptureController(launcher, new WindowsAbortHotkeyRegistrar(), ValidationDeadlines.Default);
            controller.Enable();
            desktop.MainWindow = new MainWindow(controller);
            desktop.Exit += (_, _) => launcher.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
