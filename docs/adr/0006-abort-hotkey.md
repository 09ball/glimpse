# 0006. Abort hotkey

Status: proposed (M2, Phase 6), pending independent review and acceptance.

## Context

Rule S3 requires every run path to keep a working abort. `FlowRunner` already stops at every cancellation
point when its `CancellationToken` is cancelled. Runs on the Windows desktop target move the real mouse, so the
person at the machine needs an abort that works while another window has focus.

## Decision

- **Key and mechanism.** Ctrl+Alt+F12, registered with `RegisterHotKey` (NULL window, `MOD_NOREPEAT`) on a
  dedicated message thread. No keyboard hook, no polling of key state, no input injection.
- **Location and shape.** `Glimpse.Adapters.Windows.WindowsAbortHotkey`. `TryRegister` takes the caller's
  `CancellationTokenSource` and cancels it on a press; the runner's existing cancellation does the rest. There is
  no registrar interface until a host needs one (M3). Win32 calls sit behind an internal `IWindowsHotkeyNative`
  so the logic is tested with a fake, as in ADR 0005.
- **Platforms.** A process for which `OperatingSystem.IsWindows()` is true uses the hotkey, including a Windows
  process started from a WSL shell. On Linux, including Linux processes under WSL, `TryRegister` returns
  `Unsupported` and the host's own cancellation (for the CLI, Ctrl+C) is the abort.
- **Results.** `Registered`, `Unsupported` or `Failed` (with the Win32 error when there is one). Registration
  problems never throw. A registration that completes after the 5 s readiness timeout is released at once.
- **Run policy.** On Windows a host must not start a run unless registration returned `Registered` and the
  hotkey is still listening. `Failed` blocks the run; it is not downgraded to a warning. Phase 6 implements the
  adapter only; enforcing this policy is host work in M3.
- **Lifecycle.** Registration, the message loop, the wake timer and unregistration run on one background
  thread. `Dispose` is idempotent and never cancels the caller's token source. It posts `WM_QUIT`, retrying
  every 50 ms if the post fails, and waits at most 2 s in total. Called on the listener thread it does not
  wait; the loop ends once the current message is handled. If the message loop fails, the hotkey unregisters,
  stops listening and cancels the token source, because the run would otherwise continue without its abort.
- **Fallback cleanup.** The listener starts a 250 ms `SetTimer` (no window) before it reports `Registered`.
  Windows generates `WM_TIMER` inside `GetMessage`, so a blocked loop wakes without any posted message. A
  loop that sees it is disposed exits, stops the timer and unregisters on its own thread, even if every
  `PostQuit` failed. If the timer cannot start, the hotkey is released and registration returns `Failed`
  (never `Registered`). The same applies to a registration that completes after the readiness timeout.
- **Limit.** Everything runs on the listener thread, so a listener that never returns from a cancellation
  callback cannot unregister until the callback returns. No other thread unregisters on its behalf.

## Consequences

- One registration per process at a time; a second returns `Failed` (already registered). Another
  application owning Ctrl+Alt+F12 also returns `Failed` and blocks Windows runs.
- Behaviour is tested with a fake native layer only. Delivery of a real key press is verified when a host uses
  it (M3) or in a separately authorized manual check.
- Windows may withhold the hotkey on a secure desktop (lock screen, UAC prompt); the per-step timeout still
  bounds the run.
- A press cancels the token source on the listener thread, so cancellation callbacks, and continuations that
  run inline after the cancel, execute there. A host that disposes the hotkey and registers again from such a
  continuation can find the key still held until control returns to the loop. M3 host integration must account
  for this (for example by not re-registering from a cancellation continuation).
- Host wiring (CLI, Ctrl+C, GUI) is M3 work. The validation app keeps its own copy for now.
