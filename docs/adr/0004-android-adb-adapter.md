# 0004. Android ADB capture and input adapter

Status: proposed (M2, Phase 4), pending independent review and owner acceptance.

## Context

Phase 4 adds the first real `ICaptureSource` and `IInputController`: Android devices and emulators behind ADB.
A5 forbids starting an `adb` process, or reloading state, per attempt on hot paths. S2 limits ADB use to the
device the user named.

## Decision

- **Location and dependency.** `Glimpse.Adapters.Android` in the existing `Glimpse.Adapters` project. Core is
  unchanged. Dependency: `AdvancedSharpAdbClient` 3.7.17 (restores for net10.0). It is used only as a protocol
  client to an already-running ADB server; Glimpse never starts, stops or reconfigures the server and never runs
  the `adb` executable.
- **Transport seam.** An internal `IAdbTransport` creates one short-lived `IAdbChannel` (one protocol socket) per
  operation. `AdvancedAdbTransport` is the real implementation; tests use a fake. There is no persistent
  per-device socket: a persistent client object and endpoint are reused, each operation opens its own socket and
  closes it, so cancelling an operation closes only that socket.
- **One session per device.** `AdbDeviceSession(serial, ...)` owns the serial and exposes the capture source and
  the input controller. `IInputController.ClickAsync` receives only a point, so the session keeps the size of the
  last captured frame and rejects taps outside it (and taps before any capture). This needs no Core change.
- **Explicit device.** The serial must be non-empty printable ASCII without spaces. Each operation first asks the
  server for the device list and requires the exact serial exactly once in state `device`; otherwise it fails
  with `AdbDeviceFailure.DeviceNotFound`, `DeviceOffline`, `DeviceUnauthorized` or `DeviceUnavailable`. The device
  is then selected through transport selection (`host:transport:<serial>`); the serial is never placed in a
  shell command.
- **Capture.** `exec:screencap -p`, read as raw bytes into a buffer bounded to 32 MiB plus one sentinel byte.
  `ScreenshotPng` validates the signature, IHDR and its CRC, dimensions (nonzero, at most 8192 per side, at most
  32,000,000 pixels) and chunk structure before decoding; OpenCV decodes the same snapshot to 8-bit BGR, and the
  result is copied row by row (native stride) into a packed `Bgr24` `Frame` of at most 96,000,000 bytes. These limits
  are separate from the template limits in ADR 0003, which are unchanged. Screenshots are never written to disk.
  Only the default display is captured and no orientation or coordinate transform is applied.
- **Tap.** `exec:input tap <x> <y>` with invariant-culture integers validated against the last frame. One tap
  per call; the adapter never retries and the runner owns click count and sequencing. Any output from the command
  is treated as a failure.
- **Timeout and cancellation.** Each ADB capture or input operation has a provisional default timeout of 30
  seconds (`AdbSessionOptions.DefaultOperationTimeout`, settable per session through
  `AdbSessionOptions.OperationTimeout`; it equals the default `stepTimeoutMs` but is an adapter setting, not a
  Flow field). Caller cancellation is combined with this timeout. Caller cancellation takes precedence: if the
  caller's token is cancelled, the operation is aborted promptly (the operation's socket is disposed, which
  aborts pending protocol I/O) and surfaces as `OperationCanceledException`, even if the timeout also fired.
  When only the timeout fires, the operation's own socket is likewise disposed and cleaned up, and the failure
  is `AdbDeviceFailure.Timeout` (or `TapDeliveryUncertain` for a tap already sent, see below). The shared server
  and other sessions are untouched.
- **Tap delivery is uncertain after send.** A timed-out tap must not be retried, because delivery may be
  uncertain. If the exec request was sent and then the connection fails, the timeout expires or the output is
  unexpected, the failure is `TapDeliveryUncertain`, which reports that uncertainty to the caller. A tap that
  times out before the request was sent is a plain `Timeout`. Cancelling a tap in flight cannot guarantee that
  no tap occurred. The adapter does not retry in either case.
- **Error mapping.** Adapter errors are `AdbDeviceException`. The runner already maps exceptions from capture to
  `StepFailureKind.CaptureFailed` and from input to `InputFailed`; no new outcome, field or retry rule was added.

## Consequences

- Each operation costs one extra short host round trip (device list) plus the device socket; no process spawns.
- The real `AdvancedAdbTransport` is not exercised by automated tests (tests must not touch ADB); it is thin and
  needs a manual check against a device by the owner.
- Orientation or resolution changes between capture and tap, or multiple displays, are out of scope.
