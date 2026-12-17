namespace ApexMapper.App.ViewModels;

public enum Severity
{
    Info,
    Warning,
    Error,
    Success,
    Busy,
}

public sealed record Notice(Severity Severity, string Title, string? Detail = null)
{
    // Download percentages change too often to announce each one.
    public string SpokenTitle { get; init; } = Title;
}
