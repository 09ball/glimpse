using System.Diagnostics;
using System.Runtime.Versioning;

namespace Glimpse.Adapters.Windows;

public enum AbortHotkeyStatus
{
    /// <summary>The hotkey is registered and listening.</summary>
    Registered,

    /// <summary>This platform has no global abort hotkey. The host's own cancellation is the abort.</summary>
    Unsupported,

    /// <summary>Registration did not succeed. A Windows host must not start a run.</summary>
    Failed,
}

/// <param name="Status">The outcome.</param>
/// <param name="Hotkey">Set only when <paramref name="Status"/> is <see cref="AbortHotkeyStatus.Registered"/>. Dispose it to unregister.</param>
/// <param name="Error">Why registration did not succeed. Null when registered.</param>
/// <param name="Win32Error">The Win32 error code when <c>RegisterHotKey</c> or the wake timer's <c>SetTimer</c> failed. Null otherwise.</param>
public sealed record AbortHotkeyRegistration(AbortHotkeyStatus Status, WindowsAbortHotkey? Hotkey, string? Error, int? Win32Error);

/// <summary>
/// A passive global abort hotkey (Ctrl+Alt+F12). It registers with <c>RegisterHotKey</c> on a dedicated message
/// thread; it installs no keyboard hook, polls no key state and injects no input. A press cancels the caller's
/// <see cref="CancellationTokenSource"/>, which the runner already honors. See ADR 0006.
/// </summary>
public sealed class WindowsAbortHotkey : IDisposable
{
    public const string Description = "Ctrl+Alt+F12";

    internal const int HotkeyId = 1;
    internal const uint ModAlt = 0x1;
    internal const uint ModControl = 0x2;
    internal const uint ModNoRepeat = 0x4000;
    internal const uint VkF12 = 0x7B;
    internal const uint WmHotkey = 0x0312;

    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan JoinTimeout = TimeSpan.FromSeconds(2);
    private const uint WakeIntervalMs = 250;

    private static readonly TimeSpan QuitRetryInterval = TimeSpan.FromMilliseconds(50);

    private readonly CancellationTokenSource _abort;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private readonly object _gate = new();
    private IWindowsHotkeyNative? _native;
    private uint _threadId;
    private AbortHotkeyRegistration? _result;
    private bool _abandoned;
    private bool _exited;
    private volatile bool _disposed;
    private volatile bool _listening;

    private WindowsAbortHotkey(CancellationTokenSource abort)
    {
        _abort = abort;
        _thread = new Thread(Listen) { IsBackground = true, Name = "Glimpse.AbortHotkey" };
    }

    /// <summary>True while the hotkey is registered and the listener is running.</summary>
    public bool IsListening => _listening;

    /// <summary>
    /// Registers Ctrl+Alt+F12. Never throws for a platform or registration problem and never cancels
    /// <paramref name="abort"/> itself. A press cancels it; so does a listener failure, because the run would
    /// otherwise continue without its abort.
    /// </summary>
    public static AbortHotkeyRegistration TryRegister(CancellationTokenSource abort)
    {
        ArgumentNullException.ThrowIfNull(abort);
        if (!OperatingSystem.IsWindows())
        {
            return Unsupported();
        }

        return TryRegister(abort, true, static () => CreateNative(), ReadyTimeout);
    }

    internal static AbortHotkeyRegistration TryRegister(
        CancellationTokenSource abort, bool isWindows, Func<IWindowsHotkeyNative> createNative, TimeSpan readyTimeout)
    {
        ArgumentNullException.ThrowIfNull(abort);
        if (!isWindows)
        {
            return Unsupported();
        }

        var hotkey = new WindowsAbortHotkey(abort);
        try
        {
            hotkey._thread.Start(createNative);
        }
        catch (Exception e)
        {
            return Failed($"the hotkey listener could not start: {e.Message}", null);
        }

        if (!hotkey._ready.Wait(readyTimeout))
        {
            lock (hotkey._gate)
            {
                if (hotkey._result is null)
                {
                    // The listener releases the key itself if its registration completes later.
                    hotkey._abandoned = true;
                    return Failed("hotkey registration did not complete", null);
                }
            }
        }

        return hotkey._result!;
    }

    /// <summary>
    /// Unregisters the hotkey. Idempotent, never cancels the caller's token source and waits at most two seconds.
    /// If posting <c>WM_QUIT</c> fails it is retried within that wait, and a wake timer on the listener thread
    /// makes the loop notice the disposal within about 250 ms even if no quit ever posts. Called on the listener
    /// thread (for example from a cancellation callback) it does not wait; the loop then ends as soon as the
    /// current message is handled. The one case nothing can fix from here: a listener that never returns from a
    /// cancellation callback cannot unregister until that callback returns.
    /// </summary>
    public void Dispose()
    {
        bool posted;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _listening = false;
            posted = _exited || TryPostQuit();
        }

        if (Thread.CurrentThread == _thread)
        {
            return;
        }

        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            TimeSpan remaining = JoinTimeout - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                return;
            }

            if (_thread.Join(posted ? remaining : (remaining < QuitRetryInterval ? remaining : QuitRetryInterval)))
            {
                return;
            }

            if (!posted)
            {
                lock (_gate)
                {
                    posted = _exited || TryPostQuit();
                }
            }
        }
    }

    // Caller holds _gate. A background thread ends with the process, and Windows releases the key with it.
    private bool TryPostQuit()
    {
        try
        {
            return _native!.PostQuit(_threadId);
        }
        catch
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static IWindowsHotkeyNative CreateNativeCore() => new Win32HotkeyNative();

    private static IWindowsHotkeyNative CreateNative() =>
        OperatingSystem.IsWindows() ? CreateNativeCore() : throw new PlatformNotSupportedException();

    private static AbortHotkeyRegistration Unsupported() =>
        new(AbortHotkeyStatus.Unsupported, null, "global hotkeys are only supported on Windows", null);

    private static AbortHotkeyRegistration Failed(string error, int? win32Error) =>
        new(AbortHotkeyStatus.Failed, null, error, win32Error);

    private void Listen(object? state)
    {
        IWindowsHotkeyNative native;
        bool registered;
        int error;
        try
        {
            native = ((Func<IWindowsHotkeyNative>)state!)();
            native.EnsureMessageQueue();
            uint threadId = native.CurrentThreadId();
            lock (_gate)
            {
                _native = native;
                _threadId = threadId;
            }

            registered = native.RegisterHotKey(HotkeyId, ModControl | ModAlt | ModNoRepeat, VkF12, out error);
        }
        catch (Exception e)
        {
            Complete(Failed($"hotkey registration failed: {e.Message}", null), exited: true);
            return;
        }

        if (!registered)
        {
            Complete(Failed($"{Description} is unavailable (Win32 error {error}); another app may own it", error), exited: true);
            return;
        }

        bool timerStarted;
        int timerError = 0;
        string? timerFailure = null;
        try
        {
            timerStarted = native.StartWakeTimer(WakeIntervalMs, out timerError);
        }
        catch (Exception e)
        {
            timerStarted = false;
            timerFailure = e.Message;
        }

        if (!timerStarted)
        {
            Release(native);
            string detail = timerFailure ?? $"Win32 error {timerError}";
            Complete(Failed($"the hotkey wake timer could not start ({detail})", timerFailure is null ? timerError : null), exited: true);
            return;
        }

        lock (_gate)
        {
            if (_abandoned)
            {
                _exited = true;
                Release(native);
                return;
            }

            _listening = true;
            _result = new AbortHotkeyRegistration(AbortHotkeyStatus.Registered, this, null, null);
            _ready.Set();
        }

        Pump(native);
    }

    private void Pump(IWindowsHotkeyNative native)
    {
        bool failed = false;
        while (true)
        {
            int result;
            uint message;
            nuint wParam;
            try
            {
                result = native.GetMessage(out message, out wParam);
            }
            catch
            {
                result = -1;
                message = 0;
                wParam = 0;
            }

            if (result == 0)
            {
                break;
            }

            if (result < 0)
            {
                failed = true;
                break;
            }

            if (message == WmHotkey && wParam == HotkeyId && !_disposed)
            {
                Cancel();
            }

            // Dispose on this thread (for example from a cancellation callback) cannot wait, and its WM_QUIT
            // may have failed to post, so leave the loop here rather than rely on the message.
            if (_disposed)
            {
                break;
            }
        }

        _listening = false;
        lock (_gate)
        {
            _exited = true;
        }

        Release(native);
        if (failed && !_disposed)
        {
            // Fail closed for a genuine listener failure, but never cancel once Dispose has begun.
            Cancel();
        }
    }

    private void Complete(AbortHotkeyRegistration result, bool exited)
    {
        lock (_gate)
        {
            _exited = exited;
            _result ??= result;
            _ready.Set();
        }
    }

    // Listener thread only: stop the wake timer, then release the key.
    private static void Release(IWindowsHotkeyNative native)
    {
        try
        {
            native.StopWakeTimer();
        }
        catch
        {
            // The timer dies with the thread.
        }

        Unregister(native);
    }

    private static void Unregister(IWindowsHotkeyNative native)
    {
        try
        {
            native.UnregisterHotKey(HotkeyId, out _);
        }
        catch
        {
            // Nothing more can be done; Windows releases the key when this thread ends.
        }
    }

    private void Cancel()
    {
        try
        {
            _abort.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (AggregateException)
        {
            // A cancellation callback threw. The source is cancelled regardless.
        }
    }
}
