using Glimpse.Adapters.Windows;

namespace Glimpse.Adapters.Tests.Windows;

internal sealed class FakeWindowsDesktopNative : IWindowsDesktopNative
{
    internal static readonly string[] StartupCalls = ["Probe", "GetDpi", "SetDpi", "GetDpi", "EqualDpi"];

    internal sealed class Gate
    {
        public ManualResetEventSlim Entered { get; } = new();

        public ManualResetEventSlim Release { get; } = new();

        public void WaitEntered() => Assert.True(Entered.Wait(TimeSpan.FromSeconds(10)), "the gated call was not reached");
    }

    private readonly object _sync = new();
    private readonly List<string> _calls = [];
    private readonly HashSet<int> _threads = [];
    private readonly Dictionary<string, (long Value, int Error)> _sticky = [];
    private readonly Dictionary<string, Queue<(long Value, int Error)>> _once = [];
    private readonly Dictionary<string, Exception> _throwAlways = [];
    private readonly Dictionary<(string Name, int Call), Exception> _throwOnCall = [];
    private readonly Dictionary<string, int> _callCounts = [];
    private readonly Dictionary<string, Gate> _gates = [];
    private readonly Dictionary<string, Action> _hooks = [];
    private readonly List<InputRecord[]> _inputs = [];
    private readonly List<int> _inputSizes = [];
    private readonly List<uint> _monitorInfoSizes = [];
    private readonly List<(int X, int Y, int Width, int Height, uint Rop)> _blits = [];
    private readonly List<BitmapInfoHeader> _headers = [];
    private nint _context = 100;
    private NativePoint _cursor;

    public List<(nint Handle, NativeRect Rect, bool Primary)> Monitors { get; } =
    [
        (1, new NativeRect { Left = 10, Top = 20, Right = 18, Bottom = 24 }, true),
        (2, new NativeRect { Left = -100, Top = 0, Right = 0, Bottom = 50 }, false),
    ];

    public nint Bits { get; set; } = 0x1000;

    public byte[]? SourcePixels { get; set; }

    public NativePoint? CursorReadBack { get; set; }

    public Thread? LastThread { get; private set; }

    public IReadOnlyList<string> Calls
    {
        get
        {
            lock (_sync)
            {
                return _calls.ToArray();
            }
        }
    }

    public IReadOnlyList<string> CallsAfterStartup => Calls.Skip(StartupCalls.Length).Where(c => c != "SetDpi").ToArray();

    public IReadOnlyCollection<int> ThreadIds
    {
        get
        {
            lock (_sync)
            {
                return _threads.ToArray();
            }
        }
    }

    public IReadOnlyList<InputRecord[]> Inputs
    {
        get
        {
            lock (_sync)
            {
                return _inputs.ToArray();
            }
        }
    }

    public IReadOnlyList<int> InputSizes
    {
        get
        {
            lock (_sync)
            {
                return _inputSizes.ToArray();
            }
        }
    }

    public IReadOnlyList<uint> MonitorInfoSizes
    {
        get
        {
            lock (_sync)
            {
                return _monitorInfoSizes.ToArray();
            }
        }
    }

    public IReadOnlyList<(int X, int Y, int Width, int Height, uint Rop)> Blits
    {
        get
        {
            lock (_sync)
            {
                return _blits.ToArray();
            }
        }
    }

    public IReadOnlyList<BitmapInfoHeader> Headers
    {
        get
        {
            lock (_sync)
            {
                return _headers.ToArray();
            }
        }
    }

    public nint Context => _context;

    public int Count(string name) => Calls.Count(c => c == name);

    public void Script(string name, long value, int error = 0)
    {
        lock (_sync)
        {
            _sticky[name] = (value, error);
        }
    }

    public void ScriptOnce(string name, long value, int error = 0)
    {
        lock (_sync)
        {
            if (!_once.TryGetValue(name, out Queue<(long, int)>? queue))
            {
                _once[name] = queue = new Queue<(long, int)>();
            }

            queue.Enqueue((value, error));
        }
    }

    public void ThrowAlways(string name, Exception exception)
    {
        lock (_sync)
        {
            _throwAlways[name] = exception;
        }
    }

    public void ThrowOnCall(string name, int callNumber, Exception exception)
    {
        lock (_sync)
        {
            _throwOnCall[(name, callNumber)] = exception;
        }
    }

    public Gate GateOn(string name)
    {
        var gate = new Gate();
        lock (_sync)
        {
            _gates[name] = gate;
        }

        return gate;
    }

    public void Hook(string name, Action action)
    {
        lock (_sync)
        {
            _hooks[name] = action;
        }
    }

    public void SetPrimary(int left, int top, int right, int bottom)
    {
        Monitors[0] = (Monitors[0].Handle, new NativeRect { Left = left, Top = top, Right = right, Bottom = bottom }, true);
    }

    private (long Value, int Error)? Enter(string name)
    {
        Gate? gate;
        Action? hook;
        Exception? toThrow = null;
        (long, int)? scripted = null;
        lock (_sync)
        {
            _calls.Add(name);
            _threads.Add(Environment.CurrentManagedThreadId);
            LastThread = Thread.CurrentThread;
            _gates.TryGetValue(name, out gate);
            _hooks.TryGetValue(name, out hook);
        }

        hook?.Invoke();
        if (gate is not null)
        {
            gate.Entered.Set();
            Assert.True(gate.Release.Wait(TimeSpan.FromSeconds(10)), "a gated call was never released");
        }

        lock (_sync)
        {
            _callCounts[name] = _callCounts.GetValueOrDefault(name) + 1;
            if (_throwOnCall.TryGetValue((name, _callCounts[name]), out Exception? thrown))
            {
                toThrow = thrown;
            }
            else if (_throwAlways.TryGetValue(name, out Exception? always))
            {
                toThrow = always;
            }

            if (toThrow is null && _once.TryGetValue(name, out Queue<(long, int)>? once) && once.Count > 0)
            {
                scripted = once.Dequeue();
            }
            else if (toThrow is null && _sticky.TryGetValue(name, out (long, int) sticky))
            {
                scripted = sticky;
            }
        }

        if (toThrow is not null)
        {
            throw toThrow;
        }

        return scripted;
    }

    public void ProbeDpiApis() => Enter("Probe");

    public nint GetThreadDpiContext() => (nint?)Enter("GetDpi")?.Value ?? _context;

    public nint SetThreadDpiContext(nint context)
    {
        if (Enter("SetDpi") is { } scripted)
        {
            return (nint)scripted.Value;
        }

        nint previous = _context;
        _context = context;
        return previous;
    }

    public bool AreDpiContextsEqual(nint left, nint right) => Enter("EqualDpi") is { } scripted ? scripted.Value != 0 : left == right;

    public bool EnumDisplayMonitors(MonitorVisitor visitor, out int error)
    {
        (long Value, int Error)? scripted = Enter("EnumMonitors");
        error = scripted?.Error ?? 0;
        if (scripted is { Value: 0 })
        {
            return false;
        }

        foreach ((nint handle, _, _) in Monitors.ToArray())
        {
            if (!visitor(handle))
            {
                return false;
            }
        }

        return true;
    }

    public bool GetMonitorInfo(nint monitor, ref MonitorInfo info, out int error)
    {
        (long Value, int Error)? scripted = Enter("GetMonitorInfo");
        lock (_sync)
        {
            _monitorInfoSizes.Add(info.CbSize);
        }

        error = scripted?.Error ?? 0;
        if (scripted is { Value: 0 })
        {
            return false;
        }

        (nint _, NativeRect rect, bool primary) = Monitors.First(m => m.Handle == monitor);
        info.Monitor = rect;
        info.Work = rect;
        info.Flags = primary ? 1u : 0u;
        return true;
    }

    private nint Handle(string name, nint defaultValue, out int error)
    {
        (long Value, int Error)? scripted = Enter(name);
        error = scripted?.Error ?? 0;
        return scripted is { } s ? (nint)s.Value : defaultValue;
    }

    private bool Succeeded(string name, out int error)
    {
        (long Value, int Error)? scripted = Enter(name);
        error = scripted?.Error ?? 0;
        return scripted is null || scripted.Value.Value != 0;
    }

    public nint GetScreenDc(out int error) => Handle("GetScreenDc", 0x100, out error);

    public bool ReleaseScreenDc(nint dc, out int error) => Succeeded("ReleaseScreenDc", out error);

    public nint CreateCompatibleDc(nint dc, out int error) => Handle("CreateCompatibleDc", 0x200, out error);

    public nint CreateDibSection(nint dc, in BitmapInfoHeader header, out nint bits, out int error)
    {
        lock (_sync)
        {
            _headers.Add(header);
        }

        nint bitmap = Handle("CreateDibSection", 0x300, out error);
        bits = Bits;
        return bitmap;
    }

    public nint SelectObject(nint dc, nint handle, out int error) => Handle("SelectObject", 0x400, out error);

    public bool BitBlt(nint destination, int width, int height, nint source, int sourceX, int sourceY, uint rasterOperation, out int error)
    {
        lock (_sync)
        {
            _blits.Add((sourceX, sourceY, width, height, rasterOperation));
        }

        return Succeeded("BitBlt", out error);
    }

    public bool GdiFlush(out int error) => Succeeded("GdiFlush", out error);

    public bool DeleteDc(nint dc, out int error) => Succeeded("DeleteDc", out error);

    public bool DeleteObject(nint handle, out int error) => Succeeded("DeleteObject", out error);

    public void CopyBits(nint bits, Span<byte> destination)
    {
        Enter("CopyBits");
        for (int i = 0; i < destination.Length; i++)
        {
            destination[i] = SourcePixels is { } pixels ? pixels[i] : (byte)(i % 251);
        }
    }

    public bool SetCursorPos(int x, int y, out int error)
    {
        bool ok = Succeeded("SetCursorPos", out error);
        if (ok)
        {
            _cursor = new NativePoint { X = x, Y = y };
        }

        return ok;
    }

    public bool GetCursorPos(out NativePoint point, out int error)
    {
        bool ok = Succeeded("GetCursorPos", out error);
        point = CursorReadBack ?? _cursor;
        return ok;
    }

    public uint SendInput(InputRecord[] inputs, int sizeBytes, out int error)
    {
        lock (_sync)
        {
            _inputs.Add((InputRecord[])inputs.Clone());
            _inputSizes.Add(sizeBytes);
        }

        (long Value, int Error)? scripted = Enter("SendInput");
        error = scripted?.Error ?? 0;
        return scripted is { } s ? (uint)s.Value : (uint)inputs.Length;
    }
}
