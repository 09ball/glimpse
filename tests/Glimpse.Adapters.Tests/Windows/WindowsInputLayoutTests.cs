using System.Runtime.InteropServices;
using Glimpse.Adapters.Windows;

namespace Glimpse.Adapters.Tests.Windows;

public class WindowsInputLayoutTests
{
    [Fact]
    public void Native_structs_have_the_x64_win32_layout()
    {
        Assert.Equal(8, IntPtr.Size);
        Assert.Equal(32, Marshal.SizeOf<MouseInput>());
        Assert.Equal(40, Marshal.SizeOf<InputRecord>());
        Assert.Equal(8, (int)Marshal.OffsetOf<InputRecord>(nameof(InputRecord.Mouse)));
        Assert.Equal(40, Marshal.SizeOf<MonitorInfo>());
        Assert.Equal(4, (int)Marshal.OffsetOf<MonitorInfo>(nameof(MonitorInfo.Monitor)));
        Assert.Equal(36, (int)Marshal.OffsetOf<MonitorInfo>(nameof(MonitorInfo.Flags)));
        Assert.Equal(40, Marshal.SizeOf<BitmapInfoHeader>());
        Assert.Equal(16, Marshal.SizeOf<NativeRect>());
        Assert.Equal(8, Marshal.SizeOf<NativePoint>());
    }

    [Theory]
    [InlineData(true, Architecture.X64, true)]
    [InlineData(true, Architecture.Arm64, false)]
    [InlineData(true, Architecture.X86, false)]
    [InlineData(false, Architecture.X64, false)]
    [InlineData(false, Architecture.Arm64, false)]
    public void Only_windows_x64_is_supported(bool isWindows, Architecture architecture, bool expected) =>
        Assert.Equal(expected, WindowsDesktopSession.IsSupportedPlatform(isWindows, architecture));

    private sealed class FakeLibrary : INativeLibrary
    {
        public bool CanLoad { get; init; } = true;

        public HashSet<string> Exports { get; init; } = [.. DpiApiProbe.RequiredExports];

        public Exception? ExportThrows { get; init; }

        public List<nint> Freed { get; } = [];

        public bool TryLoad(string name, out nint handle)
        {
            handle = CanLoad ? 0x77 : 0;
            return CanLoad;
        }

        public bool TryGetExport(nint handle, string name) => ExportThrows is null ? Exports.Contains(name) : throw ExportThrows;

        public void Free(nint handle) => Freed.Add(handle);
    }

    [Fact]
    public void Probe_frees_the_library_when_every_export_exists()
    {
        var library = new FakeLibrary();

        DpiApiProbe.Probe(library);

        Assert.Equal([(nint)0x77], library.Freed);
    }

    [Fact]
    public void Probe_reports_a_missing_export_and_still_frees_the_library()
    {
        var library = new FakeLibrary { Exports = ["GetThreadDpiAwarenessContext"] };

        var e = Assert.Throws<WindowsDesktopException>(() => DpiApiProbe.Probe(library));

        Assert.Equal(WindowsDesktopFailure.UnsupportedPlatform, e.Failure);
        Assert.Equal([(nint)0x77], library.Freed);
    }

    [Fact]
    public void Probe_frees_the_library_when_a_lookup_throws()
    {
        var library = new FakeLibrary { ExportThrows = new InvalidOperationException("lookup") };

        Assert.Throws<InvalidOperationException>(() => DpiApiProbe.Probe(library));

        Assert.Equal([(nint)0x77], library.Freed);
    }

    [Fact]
    public void Probe_fails_without_freeing_when_the_library_cannot_load()
    {
        var library = new FakeLibrary { CanLoad = false };

        var e = Assert.Throws<WindowsDesktopException>(() => DpiApiProbe.Probe(library));

        Assert.Equal(WindowsDesktopFailure.UnsupportedPlatform, e.Failure);
        Assert.Empty(library.Freed);
    }

    [Fact]
    public void Enumeration_bridge_visits_monitors_and_frees_its_handle()
    {
        int before = MonitorEnumerationBridge.LiveHandles;
        var seen = new List<nint>();

        bool completed = MonitorEnumerationBridge.Run(
            monitor => { seen.Add(monitor); return true; },
            state => MonitorEnumerationBridge.Dispatch(1, state) == 1 && MonitorEnumerationBridge.Dispatch(2, state) == 1);

        Assert.True(completed);
        Assert.Equal([(nint)1, 2], seen);
        Assert.Equal(before, MonitorEnumerationBridge.LiveHandles);
    }

    [Fact]
    public void Enumeration_bridge_stops_when_the_visitor_declines_and_frees_its_handle()
    {
        int before = MonitorEnumerationBridge.LiveHandles;

        bool completed = MonitorEnumerationBridge.Run(_ => false, state => MonitorEnumerationBridge.Dispatch(1, state) == 1);

        Assert.False(completed);
        Assert.Equal(before, MonitorEnumerationBridge.LiveHandles);
    }

    [Fact]
    public void Enumeration_bridge_keeps_visitor_exceptions_out_of_the_native_callback_and_rethrows_them()
    {
        int before = MonitorEnumerationBridge.LiveHandles;
        int callbackResult = -1;

        var e = Assert.Throws<InvalidOperationException>(() => MonitorEnumerationBridge.Run(
            _ => throw new InvalidOperationException("visitor"),
            state =>
            {
                callbackResult = MonitorEnumerationBridge.Dispatch(1, state);
                return false;
            }));

        Assert.Equal("visitor", e.Message);
        Assert.Equal(0, callbackResult);
        Assert.Equal(before, MonitorEnumerationBridge.LiveHandles);
    }

    [Fact]
    public void Enumeration_bridge_frees_its_handle_when_the_native_call_throws()
    {
        int before = MonitorEnumerationBridge.LiveHandles;

        Assert.Throws<InvalidOperationException>(() => MonitorEnumerationBridge.Run(_ => true, _ => throw new InvalidOperationException("native")));

        Assert.Equal(before, MonitorEnumerationBridge.LiveHandles);
    }
}
