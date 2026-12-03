namespace NSkyLabs.ProtonDrive.Cli.Terminal;

/// <summary>
/// How to ask the user to confirm something: whether there is a terminal to ask on, and the question asked there.
/// Tests pass their own answer.
/// </summary>
internal sealed record Confirmation(bool CanAsk, Func<string, string> Ask)
{
    /// <summary>Asks on the terminal (the question on stderr, the answer from stdin), when both are one.</summary>
    public static Confirmation Terminal => new(!Console.IsInputRedirected && !Console.IsErrorRedirected, ConsolePrompt.ReadLine);

    /// <summary>"y" or "yes", in any case; anything else, an empty answer included, is no.</summary>
    public static bool IsYes(string answer)
    {
        var trimmed = answer.Trim();
        return trimmed.Equals("y", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase);
    }
}
