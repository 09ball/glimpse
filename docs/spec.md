# Glimpse spec

Glimpse is a visual UI automation and testing tool for apps that DOM- and accessibility-based
tools cannot see. Flows are JSON files meant to be committed next to their images.

This document covers the **flow format v1** (implemented in M1) and the **runtime semantics**
planned for later milestones (not implemented yet).

## Flow format v1

A flow is a JSON object. The machine-readable schema is [flow-v1.schema.json](flow-v1.schema.json).

```json
{
  "formatVersion": 1,
  "steps": [
    { "type": "image", "image": "images/start-button.png" },
    { "type": "wait", "durationMs": 500 }
  ]
}
```

- `formatVersion` (required): integer. Only `1` is supported; any other value is rejected.
- `steps` (required): array with at least one step.
- Unknown fields are rejected, at the top level and in every step.
- Every step has a `type`: `"image"` or `"wait"`.

### Fields and defaults

Defaults apply when a property is omitted. A property that is present is never replaced by a default;
an invalid value is an error.

| Field | Step | Required | Default | Constraint |
|---|---|---|---|---|
| `image` | image | yes | none | non-empty relative path, see [Asset paths](#asset-paths) |
| `threshold` | image | no | `0.8` | number from 0 to 1; a match needs score >= threshold |
| `searchTimeoutMs` | image | no | `10000` | integer from 1 to 2147483647; not greater than `stepTimeoutMs` |
| `optional` | image | no | `false` | boolean |
| `clickCount` | image | no | `1` | integer from 1 to 10 |
| `durationMs` | wait | no | `1000` | integer from 1 to 2147483647; not greater than `stepTimeoutMs` |
| `stepTimeoutMs` | image, wait | no | `30000` | integer from 1 to 2147483647; total deadline for the step |

The schema describes each field and range. The loader also enforces the cross-field rule that
`searchTimeoutMs` and `durationMs` must not exceed `stepTimeoutMs`. It compares the effective values,
defaults included: `{"type":"wait","stepTimeoutMs":500}` is rejected because the default
`durationMs` of 1000 exceeds 500. Integers must be written as integers (`1000`, not `1000.5`).
The three time fields accept the inclusive Int32 range 1 to 2,147,483,647 (`2147483647` is valid,
`2147483648` is an error).

The loader reports every problem it finds, each with its location (for example `steps[2].threshold`).

### Versioning

A change to the flow format bumps `formatVersion` and ships a migration with tests. Loading a flow with
an unsupported version fails with a clear message and no other validation is attempted.

## Asset paths

Image paths are resolved beneath the directory that contains the flow file. They use `/` separators on
every platform. The loader rejects:

- rooted or absolute paths, drive paths (`C:/x.png`) and UNC paths (`//server/share/x.png`);
- backslashes, `:` anywhere, control characters (Unicode category Cc: U+0000-U+001F, U+007F-U+009F), empty segments, and `.` or `..` segments;
- paths that normalize to a location outside the flow file's directory;
- missing assets, and assets that are not regular files;
- any existing symbolic link or reparse-point component between the flow directory and the asset.

Path-containment checks use the platform's comparison (case-insensitive on Windows).

### Limitation: time of check to time of use

Validation is a point-in-time check. A file or link can change between validation and the moment a
later milestone reads the image. Race-resistant, handle-based access is deferred beyond M1. Do not treat
asset validation as a security boundary against a hostile local user; it guards against mistakes and
untrusted flow files.

## Runtime semantics (planned, not implemented in M1)

These describe M2 and later. M1 has no runner, capture, input or finders.

- An `IFlowRunner` owns sequential execution, the total per-step deadline, retries after no match,
  cancellation, progress and fail-fast handling. It uses the standard .NET cancellation and progress
  mechanisms.
- `ICaptureSource` captures one frame per request. `IFinder` checks one target against one frame and
  returns match or no match. `IInputController` performs one input action. None of them retries internally.
- Image search retries only after a no match, at a fixed 150 ms cadence. The cadence is not configurable
  and has no JSON field. The search deadline (`searchTimeoutMs`) covers the capture-and-find loop; the
  step deadline (`stepTimeoutMs`) covers the whole step. Every operation honors cancellation.
- An `optional` image step is skipped only when the search times out without a match. A missing or invalid
  asset, a capture, finder or input error, and an expired step deadline are failures.
- `clickCount` sends sequential clicks at the same matched point, without searching again. A click error
  stops the step. Clicks are not retried and earlier actions are not rolled back.
- A wait runs for `durationMs` and can be cancelled.
- Timing is plain and deterministic. Glimpse adds no randomized or humanized timing or movement.

## Image matching

The OpenCV image finder (`Glimpse.Adapters`, see [ADR 0003](adr/0003-image-matching-adapter.md)) implements
`IFinder`. It is selected through `IFinderFactory`: one finder per run, created at the first image search and
disposed when the run ends.

**Frames.** A `Frame` has a width, height, pixel format (`Gray8`, `Rgb24`, `Bgr24`, `Rgba32`, `Bgra32`), a row
stride in bytes and the pixel bytes. Dimensions must be positive, the stride at least the row size, and the
payload at least `stride * (height - 1) + rowBytes`. The memory must not change during `FindAsync`. Frames with a
non-opaque alpha byte are rejected.

**Templates.** Image files are PNG only: at most 8 MiB, at most 4096 pixels on a side, at most 8,000,000 pixels.
Animated PNG, PNGs with a `tRNS` chunk and PNGs with non-opaque alpha are rejected, as are truncated or corrupt
files. An invalid template or frame is a finder failure, not a no-match. Decoded templates are cached per run
(256 MiB cap). If a template would exceed the cap the step fails with a finder failure; it is never skipped,
evicted or matched without the cache.

**Matching.** Normalized cross-correlation (`TM_CCOEFF_NORMED`) over a scale grid. A match needs a finite score
greater than or equal to `threshold`. The best score wins; exact ties go to the scale closest to 1, then the smaller
scale, then the topmost, then the leftmost match. The reported point is the centre of the matched, resized template
rectangle. The defaults are approved provisional settings, not finalized production settings: colour (BGR)
matching and the scales 0.8, 0.9, 1.0, 1.1, 1.25. Grayscale is an unselected optimization candidate. No performance
target has been set, and the synthetic benchmark results are not production-performance claims.

## Android (ADB) capture and input

The Android adapter (`Glimpse.Adapters.Android`, see [ADR 0004](adr/0004-android-adb-adapter.md)) implements
`ICaptureSource` and `IInputController` for one device, through an already-running ADB server.

- **Explicit device.** The host supplies a non-empty serial. Every operation addresses exactly that serial.
  There is no auto-selection and no fallback. A missing, offline, unauthorized or otherwise unavailable device
  fails the operation with a capture or input failure; reconnecting only ever means the same serial again.
- **Capture.** `screencap -p` over a raw binary exec service, default display only. The PNG is validated
  (at most 32 MiB, 8192 px per side, 32,000,000 pixels) and decoded to a packed `Bgr24` frame. Nothing is
  written to disk. These capture limits are separate from the template limits above.
- **Tap.** One `input tap x y` per `ClickAsync` call, at the integer point from the last captured frame.
  Negative or out-of-bounds points are rejected, never clamped; so is a tap before any capture.
- **Limitations.** Coordinates are not transformed: the display orientation and resolution must not change
  between a capture and the tap. If a tap request fails or times out after it was sent, or the run is cancelled
  while it is in flight, whether the tap happened is unknown; it is never retried. Each operation is also bounded
  by an adapter-level 30 s safety timeout (not a Flow field).

## Windows desktop capture and input

The Windows adapter (`Glimpse.Adapters.Windows`, see [ADR 0005](adr/0005-windows-desktop-adapter.md)) implements
`ICaptureSource` and `IInputController` for the primary monitor of a Windows x64 desktop. Phase 5 status: implemented
and covered by fake-native tests. A manual run of the validation app on Windows 11 x64 verified primary-monitor
capture, physical bounds and DPI reporting at 100%, 125% and 150% display scaling. Click delivery and the other items
listed under "Validation" are not verified on a real desktop, and support for them is not claimed.

- **Scope.** Primary monitor only, in physical pixels, captured with GDI (`BitBlt`, `SRCCOPY | CAPTUREBLT`) and
  converted to a packed `Bgr24` frame. No virtual-screen or multi-monitor capture, window capture, keyboard input,
  OCR or UI-tree access. Capture is limited to 8192 pixels per side and 16,000,000 pixels.
- **Click.** One left click per `ClickAsync` call at the integer point from the last successful capture. The point must
  lie inside that capture; it is never clamped. The primary monitor rectangle is queried again and must match the
  captured one on all four edges. The cursor is moved with `SetCursorPos` and read back before the button events are
  sent in a single `SendInput` call. A click is never retried. If only part of the click was delivered, the adapter
  sends one button release and reports the outcome; if the release cannot be confirmed, mouse input is disabled for
  the session.
- **DPI.** The adapter's worker thread sets per-monitor DPI awareness v2 for that thread only and restores the
  previous context on exit. Process-wide DPI settings are never changed, and there is no fallback when v2 is
  unavailable.
- **Cancellation.** Queued work is cancelled before any native call. A native call that has started cannot be
  interrupted and completes with its real outcome.
- **Limitations.** Monitor bounds do not prove monitor identity. The display configuration or scale can change after
  the geometry is checked, and the cursor can move after it is verified. UI Privilege Isolation and secure or locked
  desktops can prevent input. One session holds one snapshot, so concurrent flows on a session cannot tell which
  frame a click belongs to.
- **Validation.** CI builds and tests the adapter on Windows x64 with fakes only, which does not prove interactive
  desktop support. A manual run of the validation app on Windows 11 x64 verified primary-monitor
  capture, physical bounds and DPI reporting at 100%, 125% and 150% display scaling. Support is claimed only for
  these. Not verified on a real desktop, and not claimed:
  - pixel content of the converted frame (the validation app reports frame size, format and stride and discards the
    pixels);
  - point mapping, cursor verification and click delivery, including a benign click on a neutral test surface;
  - exclusion of a secondary monitor;
  - a real display geometry or scale change during a capture. Detecting such a change is covered only by
    deterministic tests with simulated measurements.

  Verifying any of these requires a separate, explicitly authorized run on a neutral test surface. End-to-end runner
  abort on the desktop target is not part of this phase.

### Windows validation app

`tools/Glimpse.WindowsAdapter.Validation` (Avalonia) with `tools/Glimpse.WindowsAdapter.Validation.Worker` is a manual
tool for the validation above. It is not part of the product or of Flow execution, sends no mouse or keyboard input,
and never shows, saves or logs pixels.

- **Flow.** Nothing is captured at startup. The app first registers a passive global abort hotkey (Ctrl+Alt+F12,
  `RegisterHotKey`, no hook); if that fails, Capture stays disabled. Pressing Capture starts one worker process, bound
  to a Job Object (`KILL_ON_JOB_CLOSE`), that runs one `WindowsDesktopSession` capture and prints one JSON metadata
  line: frame size, pixel format, stride, primary-monitor bounds, and the display scale measured from Windows DPI
  (`Unavailable` if it cannot be measured; it is never inferred from frame dimensions). The frame is then discarded.
  One capture runs at a time.
- **Display metrics guard.** The worker measures the primary monitor's bounds and DPI scale from the same monitor
  handle before and after the capture. Results are decided in this order:
  1. The measurement before the capture is unavailable: `DisplayMetricsUnavailable`, and no capture takes place.
  2. The capture runs. The adapter did not report the captured bounds: `MonitorBoundsUnavailable`. This is checked
     before the measurement after the capture.
  3. The measurement after the capture is unavailable, or the scale is available on only one of the two
     measurements: `DisplayMetricsUnavailable`.
  4. Either measured bounds differ from the captured bounds, or the two scales differ: `DisplayMetricsChanged`.
  5. Otherwise `Ok`, with the scale of the second measurement.

  A scale that is unavailable on both measurements does not fail the run; the displayed scale is `Unavailable`. A
  failed result carries no frame, bounds or scale.
- **Cancel, timeout, hung.** The Cancel button and the hotkey, and the capture deadline, first ask the worker to
  cancel (stdin). A worker still running after the grace period is killed. If its exit cannot be confirmed, the app
  shows HUNG/INCOMPLETE, keeps Capture disabled, and does not claim a clean shutdown. A result that arrives after a
  cancel or timeout is discarded and is never reported as success.
- **Deadlines** (`ValidationDeadlines`): 20 s capture, 3 s cooperative grace, 5 s exit confirmation after a kill. The
  adapter has no timeout of its own and a started native call cannot be interrupted, so these bound the parent's
  wait. The capture figure covers a cold .NET start plus one BitBlt and conversion of at most 16,000,000 pixels
  (normally well under a second); the grace covers the rest of one in-flight capture; Windows ends a process
  immediately unless it is stuck in the kernel.
- **Limits.** The monitor is identified only as "primary" with its bounds; the adapter does not expose a device name.
  The GUI abort does not replace the CLI cancellation that "Safety" requires.

## Safety

Every run path keeps a working abort and a per-step timeout. On Windows the abort is the passive global hotkey Ctrl+Alt+F12 (`RegisterHotKey`, no keyboard hook) plus the host's own cancellation, and a run must not start unless the hotkey registered. On Linux, including WSL, there is no global hotkey and the abort is the host's own cancellation (for the CLI, Ctrl+C); a Windows process started from WSL follows the Windows rule. See ADR 0006. Tests use fake capture and input sources; they never drive the real desktop or a device.

## Platforms

Development and CI run on Linux. `Glimpse.Core` and its tests build and pass there. `Glimpse.App`
(Avalonia) compiles on Linux; that is not a claim that capture or input works on Linux. Windows-specific
capture and input sit behind the `ICaptureSource` and `IInputController` interfaces; the Windows adapter is
described above and builds and tests on Linux with fakes.
