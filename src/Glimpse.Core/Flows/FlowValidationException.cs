namespace Glimpse.Core.Flows;

public sealed class FlowValidationException : Exception
{
    public FlowValidationException(IReadOnlyList<string> errors)
        : base(FormatMessage(errors))
    {
        Errors = errors;
    }

    public IReadOnlyList<string> Errors { get; }

    private static string FormatMessage(IReadOnlyList<string> errors) =>
        errors.Count == 1
            ? errors[0]
            : $"{errors.Count} problems found:{Environment.NewLine}- " + string.Join(Environment.NewLine + "- ", errors);
}
