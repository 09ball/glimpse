using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Glimpse.Adapters.Windows;

internal delegate bool MonitorVisitor(nint monitor);

[StructLayout(LayoutKind.Sequential)]
internal struct NativeRect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativePoint
{
    public int X;
    public int Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MonitorInfo
{
    public uint CbSize;
    public NativeRect Monitor;
    public NativeRect Work;
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BitmapInfoHeader
{
    public uint Size;
    public int Width;
    public int Height;
    public ushort Planes;
    public ushort BitCount;
    public uint Compression;
    public uint SizeImage;
    public int XPelsPerMeter;
    public int YPelsPerMeter;
    public uint ColorsUsed;
    public uint ColorsImportant;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MouseInput
{
    public int Dx;
    public int Dy;
    public uint MouseData;
    public uint Flags;
    public uint Time;
    public nuint ExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
internal struct InputRecord
{
    public uint Type;
    public MouseInput Mouse;
}

/// <summary>
/// Every member is called only from the worker thread. Methods that report failure return the Win32 error
/// captured immediately after the native call.
/// </summary>
internal interface IWindowsDesktopNative
{
    void ProbeDpiApis();

    nint GetThreadDpiContext();

    /// <summary>Returns the previous context, or 0 on failure.</summary>
    nint SetThreadDpiContext(nint context);

    bool AreDpiContextsEqual(nint left, nint right);

    bool EnumDisplayMonitors(MonitorVisitor visitor, out int error);

    bool GetMonitorInfo(nint monitor, ref MonitorInfo info, out int error);

    nint GetScreenDc(out int error);

    bool ReleaseScreenDc(nint dc, out int error);

    nint CreateCompatibleDc(nint dc, out int error);

    nint CreateDibSection(nint dc, in BitmapInfoHeader header, out nint bits, out int error);

    /// <summary>A result of 0 or -1 (HGDI_ERROR) is a failure.</summary>
    nint SelectObject(nint dc, nint handle, out int error);

    bool BitBlt(nint destination, int width, int height, nint source, int sourceX, int sourceY, uint rasterOperation, out int error);

    bool GdiFlush(out int error);

    bool DeleteDc(nint dc, out int error);

    bool DeleteObject(nint handle, out int error);

    void CopyBits(nint bits, Span<byte> destination);

    bool SetCursorPos(int x, int y, out int error);

    bool GetCursorPos(out NativePoint point, out int error);

    /// <summary>The unsigned count of events SendInput inserted. 0 on failure.</summary>
    uint SendInput(InputRecord[] inputs, int sizeBytes, out int error);
}

internal interface INativeLibrary
{
    bool TryLoad(string name, out nint handle);

    bool TryGetExport(nint handle, string name);

    void Free(nint handle);
}

internal sealed class SystemNativeLibrary : INativeLibrary
{
    public bool TryLoad(string name, out nint handle) => NativeLibrary.TryLoad(name, out handle);

    public bool TryGetExport(nint handle, string name) => NativeLibrary.TryGetExport(handle, name, out _);

    public void Free(nint handle) => NativeLibrary.Free(handle);
}

/// <summary>Checks that the per-thread DPI APIs exist. No export address outlives the probe.</summary>
internal static class DpiApiProbe
{
    internal static readonly string[] RequiredExports =
    [
        "GetThreadDpiAwarenessContext",
        "SetThreadDpiAwarenessContext",
        "AreDpiAwarenessContextsEqual",
    ];

    internal static void Probe(INativeLibrary library)
    {
        if (!library.TryLoad("user32.dll", out nint handle))
        {
            throw new WindowsDesktopException(WindowsDesktopFailure.UnsupportedPlatform, "user32.dll could not be loaded");
        }

        try
        {
            foreach (string export in RequiredExports)
            {
                if (!library.TryGetExport(handle, export))
                {
                    throw new WindowsDesktopException(
                        WindowsDesktopFailure.UnsupportedPlatform,
                        $"user32.dll does not export {export}; per-monitor DPI awareness v2 needs Windows 10 version 1703 or later");
                }
            }
        }
        finally
        {
            library.Free(handle);
        }
    }
}

/// <summary>Carries a visitor through the native EnumDisplayMonitors callback, which must not throw.</summary>
internal static class MonitorEnumerationBridge
{
    private static int s_liveHandles;

    internal static int LiveHandles => Volatile.Read(ref s_liveHandles);

    private sealed class State(MonitorVisitor visitor)
    {
        public MonitorVisitor Visitor { get; } = visitor;

        public Exception? Error { get; set; }
    }

    internal static bool Run(MonitorVisitor visitor, Func<nint, bool> enumerate)
    {
        var state = new State(visitor);
        GCHandle handle = GCHandle.Alloc(state);
        Interlocked.Increment(ref s_liveHandles);
        try
        {
            bool completed = enumerate(GCHandle.ToIntPtr(handle));
            if (state.Error is { } error)
            {
                ExceptionDispatchInfo.Capture(error).Throw();
            }

            return completed;
        }
        finally
        {
            handle.Free();
            Interlocked.Decrement(ref s_liveHandles);
        }
    }

    /// <summary>Returns a native BOOL: 1 to continue, 0 to stop.</summary>
    internal static int Dispatch(nint monitor, nint state)
    {
        var target = (State)GCHandle.FromIntPtr(state).Target!;
        try
        {
            return target.Visitor(monitor) ? 1 : 0;
        }
        catch (Exception e)
        {
            target.Error = e;
            return 0;
        }
    }
}

[SupportedOSPlatform("windows")]
internal sealed unsafe class Win32DesktopNative : IWindowsDesktopNative
{
    public void ProbeDpiApis() => DpiApiProbe.Probe(new SystemNativeLibrary());

    public nint GetThreadDpiContext() => GetThreadDpiAwarenessContext();

    public nint SetThreadDpiContext(nint context) => SetThreadDpiAwarenessContext(context);

    public bool AreDpiContextsEqual(nint left, nint right) => AreDpiAwarenessContextsEqual(left, right);

    public bool EnumDisplayMonitors(MonitorVisitor visitor, out int error)
    {
        int lastError = 0;
        bool completed = MonitorEnumerationBridge.Run(visitor, state =>
        {
            bool result = EnumDisplayMonitorsNative(0, 0, &EnumCallback, state);
            lastError = Marshal.GetLastPInvokeError();
            return result;
        });
        error = lastError;
        return completed;
    }

    public bool GetMonitorInfo(nint monitor, ref MonitorInfo info, out int error)
    {
        bool ok = GetMonitorInfoW(monitor, ref info);
        error = Marshal.GetLastPInvokeError();
        return ok;
    }

    public nint GetScreenDc(out int error)
    {
        nint dc = GetDC(0);
        error = Marshal.GetLastPInvokeError();
        return dc;
    }

    public bool ReleaseScreenDc(nint dc, out int error)
    {
        int released = ReleaseDC(0, dc);
        error = Marshal.GetLastPInvokeError();
        return released == 1;
    }

    public nint CreateCompatibleDc(nint dc, out int error)
    {
        nint result = CreateCompatibleDC(dc);
        error = Marshal.GetLastPInvokeError();
        return result;
    }

    public nint CreateDibSection(nint dc, in BitmapInfoHeader header, out nint bits, out int error)
    {
        BitmapInfoHeader copy = header;
        nint bitmap = CreateDIBSection(dc, ref copy, 0, out bits, 0, 0);
        error = Marshal.GetLastPInvokeError();
        return bitmap;
    }

    public nint SelectObject(nint dc, nint handle, out int error)
    {
        nint previous = SelectObjectNative(dc, handle);
        error = Marshal.GetLastPInvokeError();
        return previous;
    }

    public bool BitBlt(nint destination, int width, int height, nint source, int sourceX, int sourceY, uint rasterOperation, out int error)
    {
        bool ok = BitBltNative(destination, 0, 0, width, height, source, sourceX, sourceY, rasterOperation);
        error = Marshal.GetLastPInvokeError();
        return ok;
    }

    public bool GdiFlush(out int error)
    {
        bool ok = GdiFlushNative();
        error = Marshal.GetLastPInvokeError();
        return ok;
    }

    public bool DeleteDc(nint dc, out int error)
    {
        bool ok = DeleteDC(dc);
        error = Marshal.GetLastPInvokeError();
        return ok;
    }

    public bool DeleteObject(nint handle, out int error)
    {
        bool ok = DeleteObjectNative(handle);
        error = Marshal.GetLastPInvokeError();
        return ok;
    }

    public void CopyBits(nint bits, Span<byte> destination) =>
        new ReadOnlySpan<byte>((void*)bits, destination.Length).CopyTo(destination);

    public bool SetCursorPos(int x, int y, out int error)
    {
        bool ok = SetCursorPosNative(x, y);
        error = Marshal.GetLastPInvokeError();
        return ok;
    }

    public bool GetCursorPos(out NativePoint point, out int error)
    {
        bool ok = GetCursorPosNative(out point);
        error = Marshal.GetLastPInvokeError();
        return ok;
    }

    public uint SendInput(InputRecord[] inputs, int sizeBytes, out int error)
    {
        uint sent;
        fixed (InputRecord* pointer = inputs)
        {
            sent = SendInputNative((uint)inputs.Length, pointer, sizeBytes);
        }

        error = Marshal.GetLastPInvokeError();
        return sent;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int EnumCallback(nint monitor, nint dc, nint rect, nint state) =>
        MonitorEnumerationBridge.Dispatch(monitor, state);

    [DllImport("user32.dll")]
    private static extern nint GetThreadDpiAwarenessContext();

    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AreDpiAwarenessContextsEqual(nint left, nint right);

    [DllImport("user32.dll", EntryPoint = "EnumDisplayMonitors", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitorsNative(nint dc, nint clip, delegate* unmanaged[Stdcall]<nint, nint, nint, nint, int> callback, nint state);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int ReleaseDC(nint window, nint dc);

    [DllImport("user32.dll", EntryPoint = "SetCursorPos", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPosNative(int x, int y);

    [DllImport("user32.dll", EntryPoint = "GetCursorPos", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPosNative(out NativePoint point);

    [DllImport("user32.dll", EntryPoint = "SendInput", SetLastError = true)]
    private static extern uint SendInputNative(uint count, InputRecord* inputs, int sizeBytes);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateDIBSection(nint dc, ref BitmapInfoHeader header, uint usage, out nint bits, nint section, uint offset);

    [DllImport("gdi32.dll", EntryPoint = "SelectObject", SetLastError = true)]
    private static extern nint SelectObjectNative(nint dc, nint handle);

    [DllImport("gdi32.dll", EntryPoint = "BitBlt", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBltNative(nint destination, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint rasterOperation);

    [DllImport("gdi32.dll", EntryPoint = "GdiFlush", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GdiFlushNative();

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint dc);

    [DllImport("gdi32.dll", EntryPoint = "DeleteObject", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObjectNative(nint handle);
}
