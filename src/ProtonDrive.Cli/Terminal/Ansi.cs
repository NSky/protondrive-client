namespace NSkyLabs.ProtonDrive.Cli.Terminal;

/// <summary>
/// Colors for messages on stderr. Used only when stderr is a terminal that shows them (<see cref="ConsoleSupport"/>),
/// and never when the <c>NO_COLOR</c> environment variable is set (https://no-color.org) or <c>TERM=dumb</c>; logs
/// and pipes get plain text.
/// </summary>
internal static class Ansi
{
    public static bool Enabled => ConsoleSupport.ErrorEscapes && ConsoleSupport.ColorsAllowed;

    /// <summary>Colors for stdout (the help text), on the same terms.</summary>
    public static bool OutputEnabled => ConsoleSupport.OutputEscapes && ConsoleSupport.ColorsAllowed;

    /// <summary>Headings in the help text, on stdout: bold bright blue.</summary>
    public static string Heading(string text) => OutputEnabled ? $"\u001b[{HeadingCode}m{text}\u001b[0m" : text;

    /// <summary>Something wrong that the user should fix, on stdout: bold yellow.</summary>
    public static string OutputWarning(string text) => OutputEnabled ? $"\u001b[1;33m{text}\u001b[0m" : text;

    /// <summary>Conflicts and anything that needs the user's attention.</summary>
    public static string Conflict(string text) => Wrap("1;33", text);

    public static string Warning(string text) => Wrap("33", text);

    /// <summary>Deletions and failures.</summary>
    public static string Danger(string text) => Wrap("31", text);

    public static string Error(string text) => Wrap("1;31", text);

    /// <summary>Changes sent to Proton Drive.</summary>
    public static string ToRemote(string text) => Wrap("32", text);

    /// <summary>Changes made locally from Proton Drive.</summary>
    public static string ToLocal(string text) => Wrap("36", text);

    public static string Success(string text) => Wrap("32", text);

    /// <summary>Bookkeeping that changes no files.</summary>
    public static string Dim(string text) => Wrap(ConsoleSupport.Faint ? "2" : "90", text);

    internal const string HeadingCode = "1;94";

    private static string Wrap(string code, string text) => Enabled ? $"\u001b[{code}m{text}\u001b[0m" : text;
}
