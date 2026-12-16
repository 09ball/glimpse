using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Glimpse.Adapters.Windows;

namespace Glimpse.WindowsAdapter.Validation.Worker;

/// <summary>Primary-monitor bounds and effective scale sampled together. <see cref="Scale"/> is null when unavailable.</summary>
public readonly record struct DisplayMetrics(WindowsMonitorBounds Bounds, double? Scale);

/// <summary>
/// Measures the primary monitor's effective DPI from Windows. The scale is never derived from frame dimensions.
/// </summary>
public static class DisplayScale
{
    private const double BaselineDpi = 96.0;

    public static double? FromDpi(uint dpi) => dpi == 0 ? null : dpi / BaselineDpi;

    /// <summary>Returns null (Unavailable) off Windows or when any call fails.</summary>
    public static double? MeasurePrimary() => MeasureMetrics()?.Scale;

    /// <summary>Samples primary-monitor bounds and scale together. Null off Windows or when the bounds cannot be read.</summary>
    public static DisplayMetrics? MeasureMetrics()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            return MeasureMetricsWindows();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static DisplayMetrics? MeasureMetricsWindows()
    {
        // The calling thread needs per-monitor v2 awareness, or Windows reports 96 DPI for every monitor.
        nint previous = SetThreadDpiAwarenessContext(-4);
        if (previous == 0)
        {
            return null;
        }

        try
        {
            // (0,0) always lies on the primary monitor.
            nint monitor = MonitorFromPoint(default, 1);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (monitor == 0 || !GetMonitorInfo(monitor, ref info))
            {
                return null;
            }

            var bounds = new WindowsMonitorBounds(
                info.Left, info.Top, info.Right - info.Left, info.Bottom - info.Top);
            double? scale = GetDpiForMonitor(monitor, 0, out uint dpiX, out _) == 0 ? FromDpi(dpiX) : null;
            return new DisplayMetrics(bounds, scale);
        }
        finally
        {
            SetThreadDpiAwarenessContext(previous);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public int WorkLeft;
        public int WorkTop;
        public int WorkRight;
        public int WorkBottom;
        public uint Flags;
    }

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(Point point, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);
}
