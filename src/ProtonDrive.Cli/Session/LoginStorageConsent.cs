using NSkyLabs.ProtonDrive.Cli.Terminal;
using NSkyLabs.ProtonDrive.Core.Auth;

namespace NSkyLabs.ProtonDrive.Cli.Session;

/// <summary>
/// Asks on the terminal, before signing in, how to save a login that cannot be saved encrypted as planned (see
/// <see cref="ILoginStorageConsent"/>), and words why <c>login</c> did not go ahead.
/// </summary>
internal sealed class LoginStorageConsent(Confirmation confirmation) : ILoginStorageConsent
{
    /// <summary>Whether the user answered no to saving the login as a plain file.</summary>
    public bool DeclinedPlainFile { get; private set; }

    public bool AcceptEncryptionProgram(string path)
    {
        Console.Error.WriteLine(Ansi.Danger(ProgramWarning(path)));
        return Confirmation.IsYes(confirmation.Ask("Use it to encrypt your login? If not, the login is saved as a plain file. [y/N] "));
    }

    public bool AllowUnencryptedLogin(string reason)
    {
        Console.Error.WriteLine($"Your login cannot be encrypted: {reason}");
        Console.Error.WriteLine(Ansi.Danger(
            "Saved as a plain file instead, anyone who gets a copy of it (from a backup, a synced folder or a program" + Environment.NewLine
            + $"running as you) can use your Proton account without your password or two-factor code, until you run '{AppInfo.CommandName} logout'."));
        var allowed = Confirmation.IsYes(confirmation.Ask("Log in and save the login as a plain file readable only by you? [y/N] "));
        DeclinedPlainFile = !allowed;
        return allowed;
    }

    /// <summary>The warning shown before asking to accept an encryption program found outside the trusted folders.</summary>
    public static string ProgramWarning(string path) =>
        $"Warning: systemd-creds, which encrypts your saved login, was found only at {TerminalOutput.Name(path)}," + Environment.NewLine
        + $"not in the system folders ({string.Join(", ", SystemdCredentialProtector.TrustedFolders)}). If it is not the real systemd-creds, it can read your login.";

    /// <summary>
    /// What <c>login</c> prints when it did not go ahead: usually before signing in; if saving failed after all, the
    /// new session was ended on the server, so either way the user is not logged in.
    /// </summary>
    public static string DescribeNotSaved(SessionProtectionException ex, bool declinedPlainFile)
    {
        if (declinedPlainFile)
        {
            return "Not logged in: you chose not to save the login as a plain file.";
        }

        var hint = ex.UntrustedProgram is not null
            ? $"Run '{AppInfo.CommandName} login' in a terminal to choose, or '{AppInfo.CommandName} session encrypt' to accept it first."
            : $"Run '{AppInfo.CommandName} login' in a terminal to choose a plain file, or '{AppInfo.CommandName} session decrypt' first.";
        return $"Error: {ex.Message}{Environment.NewLine}Not logged in. {hint}";
    }
}
