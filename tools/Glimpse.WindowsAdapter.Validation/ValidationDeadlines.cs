namespace Glimpse.WindowsAdapter.Validation;

// The adapter has no timeout and a started native call cannot be cancelled, so the parent enforces these deadlines.
public sealed record ValidationDeadlines(TimeSpan Capture, TimeSpan CooperativeGrace, TimeSpan ExitAfterKill)
{
    public static ValidationDeadlines Default { get; } =
        new(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5));
}
