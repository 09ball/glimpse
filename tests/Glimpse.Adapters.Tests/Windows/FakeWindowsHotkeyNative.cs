using System.Collections.Concurrent;
using Glimpse.Adapters.Windows;

namespace Glimpse.Adapters.Tests.Windows;

/// <summary>Scripted stand-in for the Win32 hotkey calls. Never loads native code.</summary>
internal sealed class FakeWindowsHotkeyNative : IWindowsHotkeyNative
{
    private const uint WmQuit = 0x0012;

    private readonly BlockingCollection<(int Result, uint Message, nuint WParam)> _queue = [];
    private int _unregisterCount;
    private int _getMessageCalls;
    private int _postQuitCalls;
    private int _postQuitFailures;
    private int _hotkeyMessagesDelivered;
    private int _otherMessagesSent;
    private volatile bool _timerActive;

    /// <summary>Number of <see cref="PostQuit"/> calls that fail before one succeeds.</summary>
    public int PostQuitFailures
    {
        get => Volatile.Read(ref _postQuitFailures);
        set => Volatile.Write(ref _postQuitFailures, value);
    }

    /// <summary>When true, <see cref="PostQuit"/> queues a hotkey press ahead of the quit message.</summary>
    public bool PressBeforeQuit { get; set; }

    /// <summary>When true, a successful <see cref="PostQuit"/> queues a message-loop failure (-1) instead of the quit.</summary>
    public bool FailInsteadOfQuit { get; set; }

    /// <summary>When set, <see cref="EnsureMessageQueue"/> throws it.</summary>
    public Exception? EnsureMessageQueueError { get; set; }

    /// <summary>When false, <see cref="StartWakeTimer"/> fails with <see cref="TimerError"/>.</summary>
    public bool TimerResult { get; set; } = true;

    public int TimerError { get; set; }

    public bool TimerActive => _timerActive;

    public uint? TimerInterval { get; private set; }

    public Thread? TimerStartThread { get; private set; }

    public Thread? TimerStopThread { get; private set; }

    /// <summary>Messages the test injected itself (presses, sends, failures), excluding timer ticks.</summary>
    public int OtherMessagesSent => Volatile.Read(ref _otherMessagesSent);

    public int PostQuitCalls => Volatile.Read(ref _postQuitCalls);

    public int HotkeyMessagesDelivered => Volatile.Read(ref _hotkeyMessagesDelivered);

    public bool RegisterResult { get; set; } = true;

    public int RegisterError { get; set; }

    /// <summary>When set, <see cref="RegisterHotKey"/> blocks until the gate opens.</summary>
    public ManualResetEventSlim? RegisterGate { get; set; }

    public ManualResetEventSlim Unregistered { get; } = new();

    public int UnregisterCount => Volatile.Read(ref _unregisterCount);

    public int GetMessageCalls => Volatile.Read(ref _getMessageCalls);

    public (int Id, uint Modifiers, uint Key)? Registered { get; private set; }

    public Thread? QueueThread { get; private set; }

    public Thread? RegisterThread { get; private set; }

    public Thread? UnregisterThread { get; private set; }

    public string? ListenerName => RegisterThread?.Name;

    public void Press(int id = 1)
    {
        Interlocked.Increment(ref _otherMessagesSent);
        _queue.Add((1, WindowsAbortHotkey.WmHotkey, (nuint)id));
    }

    public void Send(uint message, int wParam)
    {
        Interlocked.Increment(ref _otherMessagesSent);
        _queue.Add((1, message, (nuint)wParam));
    }

    public void Fail()
    {
        Interlocked.Increment(ref _otherMessagesSent);
        _queue.Add((-1, 0, 0));
    }

    /// <summary>Delivers one <c>WM_TIMER</c>, as Windows would while the timer runs. False when no timer runs.</summary>
    public bool Tick()
    {
        if (!_timerActive)
        {
            return false;
        }

        _queue.Add((1, 0x0113, 1));
        return true;
    }

    public void EnsureMessageQueue()
    {
        QueueThread = Thread.CurrentThread;
        if (EnsureMessageQueueError is not null)
        {
            throw EnsureMessageQueueError;
        }
    }

    public uint CurrentThreadId() => (uint)Environment.CurrentManagedThreadId;

    public bool RegisterHotKey(int id, uint modifiers, uint key, out int error)
    {
        RegisterThread = Thread.CurrentThread;
        RegisterGate?.Wait();
        error = RegisterResult ? 0 : RegisterError;
        if (RegisterResult)
        {
            Registered = (id, modifiers, key);
        }

        return RegisterResult;
    }

    public bool UnregisterHotKey(int id, out int error)
    {
        UnregisterThread = Thread.CurrentThread;
        Interlocked.Increment(ref _unregisterCount);
        Unregistered.Set();
        error = 0;
        return true;
    }

    public bool StartWakeTimer(uint intervalMs, out int error)
    {
        TimerStartThread = Thread.CurrentThread;
        TimerInterval = intervalMs;
        error = TimerResult ? 0 : TimerError;
        _timerActive = TimerResult;
        return TimerResult;
    }

    public void StopWakeTimer()
    {
        TimerStopThread = Thread.CurrentThread;
        _timerActive = false;
    }

    public int GetMessage(out uint message, out nuint wParam)
    {
        Interlocked.Increment(ref _getMessageCalls);
        (int result, message, wParam) = _queue.Take();
        if (message == WindowsAbortHotkey.WmHotkey)
        {
            Interlocked.Increment(ref _hotkeyMessagesDelivered);
        }

        return result;
    }

    public bool PostQuit(uint threadId)
    {
        Interlocked.Increment(ref _postQuitCalls);
        if (Interlocked.Decrement(ref _postQuitFailures) >= 0)
        {
            return false;
        }

        Interlocked.Exchange(ref _postQuitFailures, 0);
        if (PressBeforeQuit)
        {
            Press();
        }

        _queue.Add(FailInsteadOfQuit ? (-1, 0u, (nuint)0) : (0, WmQuit, (nuint)0));
        return true;
    }
}
