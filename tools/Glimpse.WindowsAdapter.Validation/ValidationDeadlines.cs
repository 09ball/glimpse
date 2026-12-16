namespace Glimpse.WindowsAdapter.Validation;

/// <summary>
/// Finite deadlines for one validation capture. The adapter has no timeout of its own, and a native call that
/// has started cannot be cancelled (see <c>docs/spec.md</c>, Windows desktop capture), so the parent enforces them.
/// </summary>
/// <param name="Capture">
/// Worker start to metadata report. Covers a cold .NET start, adapter worker-thread and DPI setup, and one
/// BitBlt plus BGRX-to-BGR conversion of at most 16,000,000 pixels (<c>WindowsCaptureLimits</c>), which is
/// memory-bound and normally well under a second. 20 s leaves a wide margin for a loaded machine without
/// leaving a wedged capture unreported for long.
/// </param>
/// <param name="CooperativeGrace">
/// After a cancel request or a natural report, how long the worker gets to exit by itself. Cooperative
/// cancellation is only observed between native calls, so this must cover the remaining part of one capture
/// in flight; 3 s is several times the normal duration of that step.
/// </param>
/// <param name="ExitAfterKill">
/// After a forced kill, how long to wait for the exit to be confirmed. Windows normally ends a process
/// immediately; a longer wait means it is stuck in the kernel (for example a GDI call), so it is reported as
/// HUNG/INCOMPLETE instead of waiting indefinitely. 5 s.
/// </param>
public sealed record ValidationDeadlines(TimeSpan Capture, TimeSpan CooperativeGrace, TimeSpan ExitAfterKill)
{
    public static ValidationDeadlines Default { get; } =
        new(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5));
}
