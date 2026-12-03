namespace NSkyLabs.ProtonDrive.Cli.Terminal;

/// <summary>
/// The symbols the CLI prints, with stand-ins where the console cannot show them (<see cref="ConsoleSupport.Symbols"/>):
/// a classic Windows console (cmd or PowerShell in their own window) writes in a legacy code page and its fonts have
/// no ⇄ or braille, so it gets plain ASCII.
/// </summary>
internal static class Glyphs
{
    /// <summary>Between a local folder and its Proton Drive folder.</summary>
    public static string Sync => ConsoleSupport.Symbols ? "⇄" : "<->";

    /// <summary>Before a file being downloaded.</summary>
    public static string Download => ConsoleSupport.Symbols ? "↓" : "v";

    /// <summary>Before a file being uploaded.</summary>
    public static string Upload => ConsoleSupport.Symbols ? "↑" : "^";

    /// <summary>Marks text left out; truncation must count its <see cref="string.Length"/>, which is 3 in ASCII.</summary>
    public static string Ellipsis => ConsoleSupport.Symbols ? "…" : "...";

    /// <summary>Between parts of the live status line.</summary>
    public static string Separator => ConsoleSupport.Symbols ? "·" : "-";

    /// <summary>The frames of the live status line's spinner.</summary>
    public static IReadOnlyList<string> Spinner => ConsoleSupport.Symbols ? Braille : Ascii;

    private static readonly string[] Braille = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];
    private static readonly string[] Ascii = ["|", "/", "-", "\\"];
}
