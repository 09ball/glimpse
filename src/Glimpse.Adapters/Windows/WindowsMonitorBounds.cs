namespace Glimpse.Adapters.Windows;

/// <summary>Physical-pixel bounds of the primary monitor, in virtual-screen coordinates.</summary>
public readonly record struct WindowsMonitorBounds(int Left, int Top, int Width, int Height);
