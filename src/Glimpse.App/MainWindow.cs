using Avalonia.Controls;
using Glimpse.Core.Flows;

namespace Glimpse.App;

// M1 foundation only: shows the Core boundary works. The editor arrives in M4.
public sealed class MainWindow : Window
{
    public MainWindow()
    {
        Title = "Glimpse";
        Content = new TextBlock { Text = $"Glimpse (flow format v{FlowFormat.CurrentVersion})" };
    }
}
