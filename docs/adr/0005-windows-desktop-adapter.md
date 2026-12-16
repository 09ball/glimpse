# 0005. Windows desktop capture and input adapter

Status: proposed (M2, Phase 5), pending independent review and acceptance.

## Context

Phase 5 adds the first desktop `ICaptureSource` and `IInputController`. Rule A3 requires platform-specific code to
sit behind those interfaces and `Glimpse.Core` and its tests to build and pass on Linux. Rule S1 forbids driving the
real desktop outside explicitly requested runs, so automated tests must not call Win32.

## Decision

- **Location.** `Glimpse.Adapters.Windows` in the existing `Glimpse.Adapters` project. No package, Core or flow
  format change. Only `Win32DesktopNative` is annotated `[SupportedOSPlatform("windows")]`; the native interface and
  the interop structs are unannotated so the layout and the logic are testable on Linux.
- **Platform guard.** `WindowsDesktopSession.Create` checks `OperatingSystem.IsWindows()` directly, then requires an
  x64 process, before constructing the native implementation. The pure `IsSupportedPlatform` helper is used by tests.
- **Native seam.** An internal `IWindowsDesktopNative` wraps every Win32 call and returns the error code read
  immediately after the call. Tests use a scripted fake and never load native libraries or call `Create`.
- **Worker thread.** One background thread executes all native work from a FIFO queue. At startup it checks that the
  per-thread DPI APIs exist, saves the thread's DPI context, sets per-monitor v2 for that thread and verifies it;
  failure is a startup error reported after the thread has exited. The saved context is restored on exit. Task
  continuations never run on the worker.
- **Queue rules.** Under one lock the order of rejection is disposed, session fault, click input fault, already
  cancelled, then enqueue. Cancelling a queued item removes it before native work. A started call is synchronous
  and uninterruptible. `Dispose` fails queued work, lets the active call finish and joins the thread. Cancellation
  registrations are released without blocking on every removal path.
- **Capture.** The primary monitor is found with `EnumDisplayMonitors` and `GetMonitorInfo` (exactly one primary,
  positive bounds); only its physical `rcMonitor` is used. Limits: 8192 per side, 16,000,000 pixels, with every
  product checked before allocation. The pixels are copied with `BitBlt` into a top-down 32-bit DIB section,
  `GdiFlush` runs on the same thread before the bits are read, and the BGRX rows are packed to `Bgr24`.
- **GDI cleanup.** Ownership is tracked only after a successful acquisition. Cleanup always runs in the order restore
  the previous bitmap (only if selection succeeded), `DeleteDC`, `DeleteObject`, `ReleaseDC`. A cleanup failure is
  attached to the primary error, discards an otherwise successful frame and faults the session.
- **Snapshot.** The full primary rectangle is published only after capture and cleanup succeed. An actual capture
  attempt invalidates the previous snapshot; a request cancelled before it starts does not.
- **Click.** The point must be inside the snapshot. The primary rectangle is queried again and compared on all four
  edges. After `SetCursorPos` the position is read back and must match. One `SendInput` call carries a left-down and
  a left-up event. Result 2 is success; 0 is `InputRejected`. Result 1 or an unexpected result or exception triggers
  one best-effort left-up. A confirmed release reports `InputPartiallyDelivered` or `InputDeliveryUncertain` and
  input stays usable; an unconfirmed release faults input for the session, fails queued clicks without native work
  and leaves queued captures running. Cancellation is checked before the cursor moves and again immediately before
  `SendInput`, and not afterwards.

## Consequences

- Support is claimed only for primary-monitor capture, physical bounds and DPI reporting, verified by a manual run of
  the validation app on Windows 11 x64 at 100%, 125% and 150% scaling. Pixel content, point mapping,
  cursor verification, click delivery, secondary-monitor exclusion and a real display geometry or scale change during
  capture are not verified on a real desktop and are not claimed; verifying them needs a separately authorized
  validation on a neutral test surface. CI on Windows runs the fake-based tests only.
- Bounds do not identify a monitor, the display or scale can change after the check, the cursor can move after it is
  verified, and UIPI or secure desktops can block input. A running native call cannot be cancelled.
- A session has a single snapshot, so concurrent flows sharing a session cannot tell which frame a click belongs to.
- Virtual-screen, multi-monitor, window, keyboard, OCR and UI-tree access are out of scope.
