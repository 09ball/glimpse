using System.Runtime.InteropServices;
using Glimpse.Core.Running;

namespace Glimpse.Adapters.Windows;

internal static class WindowsDesktopInput
{
    private const uint InputMouse = 0;
    private const uint LeftDown = 0x0002;
    private const uint LeftUp = 0x0004;

    /// <summary>
    /// Runs on the worker. Once the button events are dispatched, cancellation is not checked until the native
    /// outcome and any release have completed.
    /// </summary>
    internal static void Click(IWindowsDesktopNative native, MatchPoint point, CancellationToken cancellationToken, Func<MonitorRect?> snapshot)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (snapshot() is not { } captured)
        {
            throw new WindowsDesktopException(WindowsDesktopFailure.NoCapturedFrame, "no frame has been captured, so the click bounds are unknown");
        }

        if (point.X < 0 || point.Y < 0 || point.X >= captured.Width || point.Y >= captured.Height)
        {
            throw new WindowsDesktopException(
                WindowsDesktopFailure.InvalidCoordinates,
                $"click ({point.X}, {point.Y}) is outside the captured monitor {captured.Width}x{captured.Height}");
        }

        int physicalX;
        int physicalY;
        try
        {
            physicalX = checked(captured.Left + point.X);
            physicalY = checked(captured.Top + point.Y);
        }
        catch (OverflowException e)
        {
            throw new WindowsDesktopException(WindowsDesktopFailure.InvalidCoordinates, "click position overflows the screen coordinate range", e);
        }

        MonitorRect current = WindowsDesktopCapture.QueryPrimaryMonitor(native);
        if (current != captured)
        {
            throw new WindowsDesktopException(
                WindowsDesktopFailure.StaleGeometry,
                $"the primary monitor changed from {captured} to {current} since the last capture");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!native.SetCursorPos(physicalX, physicalY, out int error))
        {
            throw new WindowsDesktopException(WindowsDesktopFailure.CursorMoveFailed, "SetCursorPos failed", nativeError: error);
        }

        if (!native.GetCursorPos(out NativePoint position, out error))
        {
            throw new WindowsDesktopException(WindowsDesktopFailure.CursorVerificationFailed, "GetCursorPos failed after moving the cursor", nativeError: error);
        }

        if (position.X != physicalX || position.Y != physicalY)
        {
            throw new WindowsDesktopException(
                WindowsDesktopFailure.CursorVerificationFailed,
                $"the cursor is at ({position.X}, {position.Y}) instead of ({physicalX}, {physicalY})");
        }

        cancellationToken.ThrowIfCancellationRequested();
        Dispatch(native);
    }

    private static void Dispatch(IWindowsDesktopNative native)
    {
        int size = Marshal.SizeOf<InputRecord>();
        uint sent = uint.MaxValue;
        int error = 0;
        Exception? thrown = null;
        try
        {
            sent = native.SendInput([Mouse(LeftDown), Mouse(LeftUp)], size, out error);
        }
        catch (Exception e)
        {
            thrown = e;
        }

        switch (sent)
        {
            case 2:
                return;
            case 0:
                throw new WindowsDesktopException(
                    WindowsDesktopFailure.InputRejected,
                    "SendInput delivered no events; the target may be elevated or on a secure desktop",
                    nativeError: error);
            case 1:
                ReleaseButton(native, size, WindowsDesktopFailure.InputPartiallyDelivered, "only the button-down event was delivered; the button was released", thrown);
                break;
            default:
                ReleaseButton(native, size, WindowsDesktopFailure.InputDeliveryUncertain, "SendInput did not report a clean result; the button was released", thrown);
                break;
        }
    }

    private static void ReleaseButton(IWindowsDesktopNative native, int size, WindowsDesktopFailure outcome, string message, Exception? dispatchError)
    {
        uint released = 0;
        int error = 0;
        Exception? releaseError = null;
        try
        {
            released = native.SendInput([Mouse(LeftUp)], size, out error);
        }
        catch (Exception e)
        {
            releaseError = e;
        }

        if (releaseError is null && released == 1)
        {
            throw new WindowsDesktopException(outcome, message, dispatchError);
        }

        var fault = new WindowsDesktopException(
            WindowsDesktopFailure.InputFaulted,
            "the left button release could not be confirmed; mouse input is disabled for this session",
            dispatchError ?? releaseError,
            releaseError is null ? error : null)
        {
            FaultScope = WindowsDesktopFaultScope.Input,
        };
        if (dispatchError is not null && releaseError is not null)
        {
            fault.AttachCleanupErrors([releaseError]);
        }

        throw fault;
    }

    private static InputRecord Mouse(uint flags) => new()
    {
        Type = InputMouse,
        Mouse = new MouseInput { Flags = flags },
    };
}

public sealed class WindowsInputController(WindowsDesktopSession session) : IInputController
{
    public ValueTask ClickAsync(MatchPoint point, CancellationToken cancellationToken) => session.ClickAsync(point, cancellationToken);
}
