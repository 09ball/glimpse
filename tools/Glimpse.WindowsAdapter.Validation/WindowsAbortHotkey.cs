using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Glimpse.WindowsAdapter.Validation;

/// <summary>
/// Registers Ctrl+Alt+F12 with RegisterHotKey on a dedicated message thread. This is passive: no keyboard hook,
/// no input-injection API, so no mouse or keyboard events are generated. If the key is taken, registration fails.
/// </summary>
public sealed class WindowsAbortHotkeyRegistrar : IAbortHotkeyRegistrar
{
    public const string Description = "Ctrl+Alt+F12";

    public HotkeyRegistration TryRegister(Action onPressed)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new HotkeyRegistration(null, Description, "global hotkeys are only supported on Windows");
        }

        return Register(onPressed);
    }

    [SupportedOSPlatform("windows")]
    private static HotkeyRegistration Register(Action onPressed)
    {
        var ready = new ManualResetEventSlim();
        uint threadId = 0;
        int error = 0;
        bool registered = false;
        var thread = new Thread(() =>
        {
            threadId = GetCurrentThreadId();
            PeekMessageW(out _, 0, WmUser, WmUser, PmNoRemove); // creates this thread's message queue
            registered = RegisterHotKey(0, HotkeyId, ModAlt | ModControl | ModNoRepeat, VkF12);
            error = Marshal.GetLastWin32Error();
            ready.Set();
            if (!registered)
            {
                return;
            }

            while (GetMessageW(out Message message, 0, 0, 0) > 0)
            {
                if (message.Id == WmHotkey)
                {
                    try
                    {
                        onPressed();
                    }
                    catch
                    {
                    }
                }
            }

            UnregisterHotKey(0, HotkeyId);
        })
        { IsBackground = true, Name = "Glimpse.AbortHotkey" };
        thread.Start();
        if (!ready.Wait(TimeSpan.FromSeconds(5)))
        {
            return new HotkeyRegistration(null, Description, "hotkey registration did not complete");
        }

        if (!registered)
        {
            return new HotkeyRegistration(null, Description, $"{Description} is unavailable (Win32 error {error}); another app may own it");
        }

        return new HotkeyRegistration(new Handle(thread, threadId), Description, null);
    }

    [SupportedOSPlatform("windows")]
    private sealed class Handle(Thread thread, uint threadId) : IDisposable
    {
        public void Dispose()
        {
            PostThreadMessageW(threadId, WmQuit, 0, 0);
            thread.Join(TimeSpan.FromSeconds(2));
        }
    }

    private const int HotkeyId = 1;
    private const uint ModAlt = 0x1;
    private const uint ModControl = 0x2;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkF12 = 0x7B;
    private const uint WmHotkey = 0x0312;
    private const uint WmQuit = 0x0012;
    private const uint WmUser = 0x0400;
    private const uint PmNoRemove = 0;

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

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(out Message message, nint window, uint min, uint max, uint remove);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessageW(out Message message, nint window, uint min, uint max);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessageW(uint thread, uint message, nuint wParam, nint lParam);
}
