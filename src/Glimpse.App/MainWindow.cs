using Avalonia.Controls;
using Glimpse.Core.Flows;

namespace Glimpse.App;

public sealed class MainWindow : Window
{
    public MainWindow()
    {
        Title = "Glimpse";
        Content = new TextBlock { Text = $"Glimpse (flow format v{FlowFormat.CurrentVersion})" };
    }
}
