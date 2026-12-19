using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Glimpse.Adapters.Windows;

// All members run on the listener thread except PostQuit.
internal interface IWindowsHotkeyNative
{
    void EnsureMessageQueue();

    uint CurrentThreadId();

    bool RegisterHotKey(int id, uint modifiers, uint key, out int error);

    bool UnregisterHotKey(int id, out int error);

    // WM_TIMER is generated inside GetMessage, so it wakes a blocked loop without a posted message.
    bool StartWakeTimer(uint intervalMs, out int error);

    void StopWakeTimer();

    // Greater than 0 for a message, 0 for quit, -1 on error.
    int GetMessage(out uint message, out nuint wParam);

    bool PostQuit(uint threadId);
}

[SupportedOSPlatform("windows")]
internal sealed class Win32HotkeyNative : IWindowsHotkeyNative
{
    private const uint WmQuit = 0x0012;
    private const uint WmUser = 0x0400;
    private const uint PmNoRemove = 0;

    private nuint _timerId; // only touched on the listener thread

    public void EnsureMessageQueue() => PeekMessageW(out _, 0, WmUser, WmUser, PmNoRemove);

    public uint CurrentThreadId() => GetCurrentThreadId();

    public bool RegisterHotKey(int id, uint modifiers, uint key, out int error)
    {
        bool ok = RegisterHotKey(0, id, modifiers, key);
        error = Marshal.GetLastPInvokeError();
        return ok;
    }

    public bool UnregisterHotKey(int id, out int error)
    {
        bool ok = UnregisterHotKey(0, id);
        error = Marshal.GetLastPInvokeError();
        return ok;
    }

    public bool StartWakeTimer(uint intervalMs, out int error)
    {
        _timerId = SetTimer(0, 0, intervalMs, 0);
        error = Marshal.GetLastPInvokeError();
        return _timerId != 0;
    }

    public void StopWakeTimer()
    {
        if (_timerId != 0)
        {
            KillTimer(0, _timerId);
            _timerId = 0;
        }
    }

    public int GetMessage(out uint message, out nuint wParam)
    {
        int result = GetMessageW(out Message value, 0, 0, 0);
        message = value.Id;
        wParam = value.WParam;
        return result;
    }

    public bool PostQuit(uint threadId) => PostThreadMessageW(threadId, WmQuit, 0, 0);

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint window, int id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nuint SetTimer(nint window, nuint id, uint elapse, nint callback);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool KillTimer(nint window, nuint id);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(out Message message, nint window, uint min, uint max, uint remove);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessageW(out Message message, nint window, uint min, uint max);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessageW(uint thread, uint message, nuint wParam, nint lParam);
}
