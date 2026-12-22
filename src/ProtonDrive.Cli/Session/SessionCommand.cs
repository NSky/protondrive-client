using NSkyLabs.ProtonDrive.Cli.Terminal;

namespace NSkyLabs.ProtonDrive.Cli.Session;

/// <summary><c>session encrypt|decrypt|status</c>: how the saved login is stored on disk.</summary>
internal static class SessionCommand
{
    public static string Usage => $"""
        Usage:
          {AppInfo.CommandName} session status    Show where the saved login is and whether it is encrypted
          {AppInfo.CommandName} session encrypt   Encrypt it, tied to this computer and user ({MethodHelp})
          {AppInfo.CommandName} session decrypt   Store it as a plain file readable only by you again (asks first;
                                     -y or --yes does not)
        """;

    /// <param name="confirmation">How <c>decrypt</c> asks; the terminal when null.</param>
    public static int Run(string[] args, SessionStore store, Confirmation? confirmation = null)
    {
        var flags = args.Where(a => a.StartsWith('-')).ToHashSet(StringComparer.Ordinal);
        var positional = args.Where(a => !a.StartsWith('-')).ToArray();
        var assumeYes = flags.Overlaps(["-y", "--yes"]);
        var allowedFlags = positional is ["decrypt"] ? new[] { "-y", "--yes" } : [];

        if (positional.Length != 1 || flags.Except(allowedFlags).Any())
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        switch (positional[0])
        {
            case "status":
                Console.WriteLine(Describe(store));
                if (store.IsEncrypted && store.UntrustedEncryptionProgram is { } untrusted)
                {
                    Console.WriteLine($"systemd-creds was found only at {TerminalOutput.Name(untrusted)}, outside the system folders: '{AppInfo.CommandName} session encrypt' asks whether to use it.");
                }

                return 0;

            case "encrypt":
                if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
                {
                    Console.Error.WriteLine("Encrypting the session is only available on Linux (systemd-creds), Windows and macOS.");
                    return 1;
                }

                if (store.UntrustedEncryptionProgram is { } program)
                {
                    var accepted = AcceptProgram(store, program, confirmation ?? Confirmation.Terminal);
                    if (accepted != 0 || store.HasSavedSession && store.IsEncrypted)
                    {
                        return accepted;
                    }
                }

                Console.WriteLine(store.SetEncrypted(true)
                    ? $"The session is now encrypted with {Method}: {store.EncryptedFilePath}. Later logins are encrypted too.{(OperatingSystem.IsLinux() ? " Each command takes about a second longer to start." : string.Empty)}"
                    : "The session is already encrypted.");
                return 0;

            case "decrypt":
                return Decrypt(store, assumeYes, confirmation ?? Confirmation.Terminal);

            default:
                Console.Error.WriteLine($"Unknown session command '{args[0]}'.");
                Console.Error.WriteLine(Usage);
                return 2;
        }
    }

    /// <summary>
    /// Asks whether to trust a systemd-creds found only outside the system folders, and remembers a yes. Nothing is
    /// run or changed on a no.
    /// </summary>
    private static int AcceptProgram(SessionStore store, string program, Confirmation confirmation)
    {
        if (!confirmation.CanAsk)
        {
            Console.Error.WriteLine($"systemd-creds was found only at {program}, outside the system folders. Not asking without a terminal: run this in one to accept it.");
            return 2;
        }

        Console.Error.WriteLine(Ansi.Danger(LoginStorageConsent.ProgramWarning(program)));
        if (!Confirmation.IsYes(confirmation.Ask("Use it to encrypt your login? [y/N] ")))
        {
            Console.Error.WriteLine("Nothing changed.");
            return 1;
        }

        store.AcceptEncryptionProgram(program);
        if (store.HasSavedSession && store.IsEncrypted)
        {
            Console.WriteLine($"systemd-creds at {program} is now trusted; the session stays encrypted with it.");
        }

        return 0;
    }

    /// <summary>
    /// Turns encryption off, after a warning in red and a y/N question, since a plain session file is as good as a
    /// login to anyone who gets a copy. Nothing is asked when nothing would change.
    /// </summary>
    private static int Decrypt(SessionStore store, bool assumeYes, Confirmation confirmation)
    {
        if (!store.IsEncrypted)
        {
            Console.WriteLine("The session is not encrypted.");
            return 0;
        }

        if (!assumeYes)
        {
            if (!confirmation.CanAsk)
            {
                Console.Error.WriteLine("Not asking for confirmation without a terminal: add --yes to decrypt the session.");
                return 2;
            }

            Console.Error.WriteLine(Ansi.Danger(DecryptWarning(store)));
            if (!Confirmation.IsYes(confirmation.Ask(store.HasSavedSession ? "Decrypt the saved login? [y/N] " : "Turn off encryption for later logins? [y/N] ")))
            {
                Console.Error.WriteLine("Nothing changed: the session stays encrypted.");
                return 1;
            }
        }

        store.SetEncrypted(false);
        Console.WriteLine(store.HasSavedSession
            ? $"The session is now a plain file readable only by you: {store.FilePath}."
            : $"Encryption is off: later logins are saved as a plain file readable only by you: {store.FilePath}.");
        return 0;
    }

    /// <summary>The warning <c>session decrypt</c> shows before it asks.</summary>
    internal static string DecryptWarning(SessionStore store)
    {
        var what = store.HasSavedSession
            ? $"Warning: this saves your login as a plain, unencrypted file: {TerminalOutput.Name(store.FilePath)}"
            : $"Warning: later logins will be saved as a plain, unencrypted file: {TerminalOutput.Name(store.FilePath)}";
        return what + Environment.NewLine
            + "Anyone who gets a copy of it (from a backup, a synced folder or a program running as you) can use your" + Environment.NewLine
            + $"Proton account without your password or two-factor code, until you run '{AppInfo.CommandName} logout'.";
    }

    /// <summary>What encrypts the session on this OS (see <c>SessionProtectors</c>).</summary>
    private static string Method =>
        OperatingSystem.IsWindows() ? "Windows DPAPI" : OperatingSystem.IsMacOS() ? "a key in your macOS keychain" : "systemd-creds";

    private static string MethodHelp =>
        OperatingSystem.IsWindows() ? "Windows DPAPI, the default"
        : OperatingSystem.IsMacOS() ? "the macOS keychain, the default"
        : "systemd-creds, the default with systemd 256+";

    /// <summary>One line for <c>session status</c> and <c>whoami</c>.</summary>
    public static string Describe(SessionStore store) => (store.HasSavedSession, store.IsEncrypted) switch
    {
        (true, true) => $"Encrypted with {Method}, readable only on this computer by this user: {store.EncryptedFilePath}",
        (true, false) => $"Plain file, readable only by you (encrypt it with '{AppInfo.CommandName} session encrypt'): {store.FilePath}",
        (false, true) => $"No saved login. Logging in saves it encrypted with {Method}, readable only on this computer by this user: {store.EncryptedFilePath}",
        (false, false) => $"No saved login. Logging in saves it as a plain file readable only by you: {store.FilePath}",
    };
}
