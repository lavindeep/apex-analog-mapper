using ApexMapper.Windows.Input;

namespace ApexMapper.App.ViewModels;

/// <summary>Sentence pieces the cards share.</summary>
internal static class Wording
{
    // Diagnostics shared with logs and session code keep their original punctuation there.
    public static string Hint(string text) =>
        text.Contains(". ", StringComparison.Ordinal) || text.Contains(".\n", StringComparison.Ordinal) ? text : text.TrimEnd('.');

    /// <summary>"W", "W and S", "W, S and D".</summary>
    public static string List(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];

    /// <summary>B10: why the app leaves the game alone, and what to do, or null when it maps the game.</summary>
    public static StatusWarning? RunAsAdministrator(Elevation elevation, string game) => elevation switch
    {
        Elevation.Elevated => new($"{game} runs as administrator", AdminFix,
            "Because the game runs as administrator and this app does not, this app leaves it alone. " + LeftAlone),
        Elevation.Unknown => new($"{game} may run as administrator", AdminFix,
            "Windows would not say whether the game runs as administrator, so this app leaves it alone. " + LeftAlone),
        _ => null,
    };

    private const string AdminFix = "Keys pass through. The controller stays at rest.\nReopen Apex Analog Mapper with Run as administrator.";

    private const string LeftAlone = "Its keys reach it as plain key presses and the controller stays at rest. " +
        "To map it, close this app, then right-click it and choose Run as administrator.";
}
