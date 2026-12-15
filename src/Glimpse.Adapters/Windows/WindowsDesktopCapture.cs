using System.Buffers;
using System.Runtime.InteropServices;
using Glimpse.Core.Running;

namespace Glimpse.Adapters.Windows;

/// <summary>Physical-pixel rectangle of the primary monitor in virtual-screen coordinates.</summary>
internal readonly record struct MonitorRect(int Left, int Top, int Right, int Bottom)
{
    public long Width => (long)Right - Left;

    public long Height => (long)Bottom - Top;
}

internal static class WindowsDesktopCapture
{
    private const uint SrcCopy = 0x00CC0020;
    private const uint CaptureBlt = 0x40000000;
    private const uint MonitorInfoPrimary = 1;
    private static readonly nint HgdiError = -1;

    internal static MonitorRect QueryPrimaryMonitor(IWindowsDesktopNative native)
    {
        MonitorRect? primary = null;
        int primaryCount = 0;
        WindowsDesktopException? visitFailure = null;

        bool Visit(nint monitor)
        {
            var info = new MonitorInfo { CbSize = (uint)Marshal.SizeOf<MonitorInfo>() };
            if (!native.GetMonitorInfo(monitor, ref info, out int infoError))
            {
                visitFailure = new WindowsDesktopException(WindowsDesktopFailure.MonitorInfoFailed, "GetMonitorInfo failed", nativeError: infoError);
                return false;
            }

            if ((info.Flags & MonitorInfoPrimary) != 0)
            {
                primaryCount++;
                primary = new MonitorRect(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
            }

            return true;
        }

        bool completed;
        int enumError;
        try
        {
            completed = native.EnumDisplayMonitors(Visit, out enumError);
        }
        catch (WindowsDesktopException)
        {
            throw;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new WindowsDesktopException(WindowsDesktopFailure.MonitorCallbackFailed, $"monitor enumeration callback failed: {e.Message}", e);
        }

        if (visitFailure is not null)
        {
            throw visitFailure;
        }

        if (!completed)
        {
            throw new WindowsDesktopException(WindowsDesktopFailure.MonitorEnumerationFailed, "EnumDisplayMonitors failed", nativeError: enumError);
        }

        if (primaryCount == 0)
        {
            throw new WindowsDesktopException(WindowsDesktopFailure.PrimaryMonitorMissing, "no primary monitor was reported");
        }

        if (primaryCount > 1)
        {
            throw new WindowsDesktopException(WindowsDesktopFailure.PrimaryMonitorAmbiguous, $"{primaryCount} monitors are marked primary");
        }

        MonitorRect rect = primary!.Value;
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            throw new WindowsDesktopException(WindowsDesktopFailure.InvalidMonitorBounds, $"primary monitor bounds {rect} are empty or inverted");
        }

        return rect;
    }

    /// <summary>Runs on the worker. <paramref name="beginAttempt"/> invalidates the previous snapshot; <paramref name="publish"/> stores the new one.</summary>
    internal static Frame Capture(IWindowsDesktopNative native, CancellationToken cancellationToken, Action beginAttempt, Action<MonitorRect> publish)
    {
        cancellationToken.ThrowIfCancellationRequested();
        beginAttempt();

        MonitorRect rect = QueryPrimaryMonitor(native);
        WindowsCaptureLimits.Layout layout = WindowsCaptureLimits.Validate(rect.Width, rect.Height);

        byte[] source = ArrayPool<byte>.Shared.Rent(layout.SourceBytes);
        try
        {
            CopyPrimary(native, rect, layout, source, out WindowsDesktopException? failure);
            if (failure is not null)
            {
                throw failure;
            }

            byte[] output = ConvertBgrxToBgr(source.AsSpan(0, layout.SourceBytes), layout);
            cancellationToken.ThrowIfCancellationRequested();
            publish(rect);
            return Frame.CreatePacked(layout.Width, layout.Height, FramePixelFormat.Bgr24, output);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(source);
        }
    }

    private static void CopyPrimary(
        IWindowsDesktopNative native,
        MonitorRect rect,
        WindowsCaptureLimits.Layout layout,
        byte[] destination,
        out WindowsDesktopException? failure)
    {
        nint screenDc = 0;
        nint memoryDc = 0;
        nint bitmap = 0;
        nint previousBitmap = 0;
        bool selected = false;
        Exception? primary = null;
        var cleanupErrors = new List<Exception>();

        try
        {
            screenDc = native.GetScreenDc(out int error);
            if (screenDc == 0)
            {
                throw Native("GetDC(NULL) failed", error);
            }

            memoryDc = native.CreateCompatibleDc(screenDc, out error);
            if (memoryDc == 0)
            {
                throw Native("CreateCompatibleDC failed", error);
            }

            var header = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                Width = layout.Width,
                Height = -layout.Height,
                Planes = 1,
                BitCount = 32,
                Compression = 0,
            };
            bitmap = native.CreateDibSection(screenDc, header, out nint bits, out error);
            if (bitmap == 0)
            {
                throw Native("CreateDIBSection failed", error);
            }

            if (bits == 0)
            {
                throw new WindowsDesktopException(WindowsDesktopFailure.CaptureFailed, "CreateDIBSection returned no pixel memory");
            }

            previousBitmap = native.SelectObject(memoryDc, bitmap, out error);
            if (previousBitmap == 0 || previousBitmap == HgdiError)
            {
                throw Native("SelectObject failed", error);
            }

            selected = true;
            if (!native.BitBlt(memoryDc, layout.Width, layout.Height, screenDc, rect.Left, rect.Top, SrcCopy | CaptureBlt, out error))
            {
                throw Native("BitBlt failed", error);
            }

            if (!native.GdiFlush(out error))
            {
                throw Native("GdiFlush failed", error);
            }

            native.CopyBits(bits, destination.AsSpan(0, layout.SourceBytes));
        }
        catch (Exception e)
        {
            primary = e;
        }

        if (selected)
        {
            Cleanup(cleanupErrors, "restoring the previous bitmap", () =>
            {
                nint restored = native.SelectObject(memoryDc, previousBitmap, out int e);
                return (restored != 0 && restored != HgdiError, e);
            });
        }

        if (memoryDc != 0)
        {
            Cleanup(cleanupErrors, "DeleteDC", () => (native.DeleteDc(memoryDc, out int e), e));
        }

        if (bitmap != 0)
        {
            Cleanup(cleanupErrors, "DeleteObject", () => (native.DeleteObject(bitmap, out int e), e));
        }

        if (screenDc != 0)
        {
            Cleanup(cleanupErrors, "ReleaseDC", () => (native.ReleaseScreenDc(screenDc, out int e), e));
        }

        failure = primary is null ? null : primary as WindowsDesktopException
            ?? new WindowsDesktopException(WindowsDesktopFailure.CaptureFailed, $"screen capture failed: {primary.Message}", primary);
        if (cleanupErrors.Count > 0)
        {
            failure ??= new WindowsDesktopException(WindowsDesktopFailure.CleanupFailed, "GDI cleanup failed after capture, so the frame was discarded");
            failure.AttachCleanupErrors(cleanupErrors);
            failure.FaultScope = WindowsDesktopFaultScope.Session;
        }
    }

    private static void Cleanup(List<Exception> errors, string step, Func<(bool Succeeded, int Error)> action)
    {
        try
        {
            (bool succeeded, int error) = action();
            if (!succeeded)
            {
                errors.Add(new WindowsDesktopException(WindowsDesktopFailure.CleanupFailed, $"{step} failed", nativeError: error));
            }
        }
        catch (Exception e)
        {
            errors.Add(new WindowsDesktopException(WindowsDesktopFailure.CleanupFailed, $"{step} threw: {e.Message}", e));
        }
    }

    private static WindowsDesktopException Native(string message, int error) =>
        new(WindowsDesktopFailure.CaptureFailed, message, nativeError: error);

    internal static byte[] ConvertBgrxToBgr(ReadOnlySpan<byte> source, WindowsCaptureLimits.Layout layout)
    {
        var output = new byte[layout.OutputBytes];
        for (int y = 0; y < layout.Height; y++)
        {
            ReadOnlySpan<byte> sourceRow = source.Slice(y * layout.SourceStride, layout.SourceStride);
            Span<byte> outputRow = output.AsSpan(y * layout.OutputStride, layout.OutputStride);
            for (int x = 0; x < layout.Width; x++)
            {
                outputRow[x * 3] = sourceRow[x * 4];
                outputRow[x * 3 + 1] = sourceRow[x * 4 + 1];
                outputRow[x * 3 + 2] = sourceRow[x * 4 + 2];
            }
        }

        return output;
    }
}

public sealed class WindowsCaptureSource(WindowsDesktopSession session) : ICaptureSource
{
    public ValueTask<Frame> CaptureAsync(CancellationToken cancellationToken) => session.CaptureAsync(cancellationToken);
}
