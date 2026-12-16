using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Glimpse.WindowsAdapter.Validation.Worker;

/// <summary>
/// Measures the primary monitor's effective DPI from Windows. The scale is never derived from frame dimensions.
/// </summary>
public static class DisplayScale
{
    private const double BaselineDpi = 96.0;

    public static double? FromDpi(uint dpi) => dpi == 0 ? null : dpi / BaselineDpi;

    /// <summary>Returns null (Unavailable) off Windows or when any call fails.</summary>
    public static double? MeasurePrimary()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            return MeasureWindows();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static double? MeasureWindows()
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
            if (monitor == 0 || GetDpiForMonitor(monitor, 0, out uint dpiX, out _) != 0)
            {
                return null;
            }

            return FromDpi(dpiX);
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

    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(Point point, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);
}
