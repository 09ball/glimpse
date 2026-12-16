using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Glimpse.WindowsAdapter.Validation;

public sealed class MainWindow : Window
{
    private readonly CaptureController _controller;
    private readonly Button _capture = new() { Content = "Capture" };
    private readonly Button _cancel = new() { Content = "Cancel" };
    private readonly TextBlock _state = new() { FontSize = 20, FontWeight = FontWeight.Bold };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _monitor = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _frame = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _scale = new() { TextWrapping = TextWrapping.Wrap };
    private bool _closing;

    public MainWindow(CaptureController controller)
    {
        _controller = controller;
        Title = "Glimpse Windows adapter validation";
        Width = 640;
        Height = 480;

        var hotkey = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = controller.HotkeyRegistered
                ? $"Abort hotkey registered: {controller.HotkeyDescription} (passive; cancels a running capture)."
                : $"Abort hotkey NOT registered, capture is disabled: {controller.HotkeyError}",
        };

        _capture.Click += async (_, _) => await RunCaptureAsync();
        _cancel.Click += (_, _) => _controller.Cancel();
        _controller.StateChanged += state => Dispatcher.UIThread.Post(() => Refresh(state));
        Closing += OnClosing;

        Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(16),
            Spacing = 8,
            Children =
            {
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = "Captures the primary monitor once, in a separate worker process, only when you press Capture. "
                        + "It reports metadata only. Pixels are discarded and never shown or saved. No mouse or keyboard input is sent.",
                },
                hotkey,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _capture, _cancel } },
                _state,
                _message,
                Labeled("Primary monitor", _monitor),
                Labeled("Frame", _frame),
                Labeled("Display scale", _scale),
            },
        };
        Refresh(CaptureState.Idle);
    }

    private static StackPanel Labeled(string label, TextBlock value) => new()
    {
        Children = { new TextBlock { Text = label, FontWeight = FontWeight.SemiBold }, value },
    };

    private async Task RunCaptureAsync()
    {
        if (!_controller.CanCapture)
        {
            return;
        }

        CaptureOutcome outcome;
        try
        {
            outcome = await _controller.CaptureAsync();
        }
        catch (InvalidOperationException e)
        {
            _message.Text = e.Message;
            return;
        }

        _message.Text = outcome.Message;
        _monitor.Text = ResultFormatter.Monitor(outcome.Report);
        _frame.Text = ResultFormatter.Frame(outcome.Report);
        _scale.Text = ResultFormatter.Scale(outcome.Report);
    }

    private void Refresh(CaptureState state)
    {
        _state.Text = ResultFormatter.StateLabel(state);
        _capture.IsEnabled = _controller.CanCapture;
        _cancel.IsEnabled = state == CaptureState.Capturing;
        if (state == CaptureState.Idle)
        {
            _message.Text = _controller.HotkeyRegistered ? "Press Capture to run one capture." : "Capture is disabled.";
            _monitor.Text = ResultFormatter.Monitor(null);
            _frame.Text = ResultFormatter.Frame(null);
            _scale.Text = ResultFormatter.Scale(null);
        }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closing)
        {
            return;
        }

        e.Cancel = true;
        _closing = true;
        _capture.IsEnabled = false;
        _cancel.IsEnabled = false;
        _message.Text = "Closing: stopping any worker...";
        await _controller.DisposeAsync();
        if (!_controller.DisposedCleanly)
        {
            _message.Text = "Worker termination was not confirmed, so this is not a clean shutdown. Close the window again to exit; Windows is expected to end the worker then (Job Object).";
            return;
        }

        Close();
    }
}
