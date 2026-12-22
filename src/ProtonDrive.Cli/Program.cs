using System.Runtime.InteropServices;
using NSkyLabs.ProtonDrive;
using NSkyLabs.ProtonDrive.Cli;
using NSkyLabs.ProtonDrive.Cli.Drive;
using NSkyLabs.ProtonDrive.Cli.Mcp;
using NSkyLabs.ProtonDrive.Cli.Service;
using NSkyLabs.ProtonDrive.Cli.Session;
using NSkyLabs.ProtonDrive.Cli.Sync;
using NSkyLabs.ProtonDrive.Cli.Terminal;
using NSkyLabs.ProtonDrive.Core.Auth;
using NSkyLabs.ProtonDrive.Core.Diagnostics;
using NSkyLabs.ProtonDrive.Sync;
using Proton.Sdk.Api;

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

// systemd and launchd stop services with SIGTERM: finish the current step and exit cleanly.
using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
{
    context.Cancel = true;
    cts.Cancel();
});

// Run by 'service run' on Windows: its stop request, the counterpart of SIGTERM.
using var stopRequest = BackgroundRunner.WatchForStopRequest(cts);

// On Windows: escape codes (colors, live displays) and UTF-8 output, put back at exit. First, since setting the
// encoding replaces Console.Out, which the writers below wrap.
using var consoleSupport = ConsoleSupport.Initialize();

// Names from Proton Drive and the disk must not control the terminal (escape sequences in file names).
TerminalOutput.Install();

// What a long step is doing: a live status line on a terminal, an occasional line in logs. The whole command is one
// operation, so one tracker collects the steps the libraries report while it runs.
// No live line for the MCP server: its stderr is the client's log, not a terminal anyone watches.
var activity = new ActivityTracker();
using var tracking = Activity.Track(activity);
await using var activityStatus = ActivityStatus.Start(
    showLiveLine: !args.Any(a => a is "--no-progress" or "-q" or "--quiet") && args.FirstOrDefault() != "mcp",
    activity);

// Where this user's data lives, and how the client identifies itself: built once and passed down.
var options = AppInfo.ForThisUser();
var sessionStore = new SessionStore(options.ConfigDirectory);
var account = new ProtonDriveAccount(options);
var command = args.Length > 0 ? args[0] : "help";

// The progress flags only turn off the status line here; commands without a transfer display ignore them.
var commandArgs = args.Where(a => a is not ("--no-progress" or "-q" or "--quiet")).ToArray();

try
{
    switch (command)
    {
        case "login":
        {
            var username = GetOption(args, "--username", "-u");
            var browser = args.Contains("--browser") || args.Contains("-b");
            if (browser && username is not null)
            {
                Console.Error.WriteLine("--browser and --username cannot be combined: you choose the account in the browser.");
                return 2;
            }

            // Asked before signing in. Without a terminal nothing can be asked: a login that cannot be saved encrypted as
            // planned does not go ahead.
            var confirmation = Confirmation.Terminal;
            var consent = new LoginStorageConsent(confirmation);
            var askable = confirmation.CanAsk ? consent : null;
            AuthenticatedContext context;
            try
            {
                context = browser
                    ? (await account.LoginInBrowserAsync(ShowSignInUrl, askable, cts.Token)).Context
                    : (await account.LoginAsync(new ConsoleLoginPrompter(), username, askable, cts.Token)).Context;
            }
            catch (SessionProtectionException ex)
            {
                Console.Error.WriteLine(LoginStorageConsent.DescribeNotSaved(ex, consent.DeclinedPlainFile));
                return 1;
            }

            var address = await context.AccountClient.GetCurrentUserDefaultAddressAsync(cts.Token);
            Console.WriteLine($"Logged in as {context.Session.Username} <{address.EmailAddress}>.");
            return 0;
        }

        case "logout":
        {
            var (wasLoggedIn, warning) = await account.LogoutAsync(cts.Token);
            if (warning is not null)
            {
                Console.Error.WriteLine($"Warning: {warning}");
            }

            Console.WriteLine(wasLoggedIn ? "Logged out." : "Not logged in.");
            return 0;
        }

        case "whoami":
        case "status":
        {
            var context = (await account.ResumeAsync(cts.Token)).Context;
            var address = await context.AccountClient.GetCurrentUserDefaultAddressAsync(cts.Token);
            var keyState = "locked";
            try
            {
                await context.AccountClient.GetAddressPrimaryPrivateKeyAsync(address.Id, cts.Token);
                keyState = "unlocked";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                keyState = $"locked ({ex.Message})";
            }

            Console.WriteLine($"User:          {context.Session.Username}");
            Console.WriteLine($"Email:         {address.EmailAddress}");
            Console.WriteLine($"User ID:       {context.Session.UserId}");
            Console.WriteLine($"Session ID:    {context.Session.SessionId}");
            Console.WriteLine($"Password mode: {context.Session.PasswordMode}");
            Console.WriteLine($"Account keys:  {keyState}");
            Console.WriteLine($"Logged in at:  {context.Stored.CreatedAt.ToLocalTime():u}");
            Console.WriteLine($"Saved login:   {SessionCommand.Describe(sessionStore)}");
            return 0;
        }

        case "ls":
        case "list":
        {
            var session = await account.ResumeAsync(cts.Token);
            return await ListCommand.RunAsync(session.Files, commandArgs.Length > 1 ? commandArgs[1] : null, cts.Token);
        }

        case "info":
        case "stat":
        {
            var positional = commandArgs.Skip(1).Where(a => !a.StartsWith('-')).ToArray();
            if (positional.Length == 0 || commandArgs.Skip(1).Any(a => a.StartsWith('-')))
            {
                Console.Error.WriteLine(InfoCommand.Usage);
                return 2;
            }

            var session = await account.ResumeAsync(cts.Token);
            return await InfoCommand.RunAsync(session.Context, positional, cts.Token);
        }

        case "download":
        case "get":
        {
            var flags = args.Skip(1).Where(a => a.StartsWith('-')).ToHashSet(StringComparer.Ordinal);
            var positional = args.Skip(1).Where(a => !a.StartsWith('-')).ToArray();
            var unknownFlags = flags.Except(["--no-progress", "-q", "--quiet"]).ToArray();

            if (positional.Length != 2 || unknownFlags.Length > 0)
            {
                Console.Error.WriteLine($"Usage: {AppInfo.CommandName} download <remote-path> <local-folder> [--no-progress]");
                return 2;
            }

            var showProgress = !flags.Overlaps(["--no-progress", "-q", "--quiet"]);
            var session = await account.ResumeAsync(cts.Token);
            return await DownloadCommand.RunAsync(session.Files, positional[0], positional[1], showProgress, cts.Token);
        }

        case "upload":
        case "put":
        {
            var flags = args.Skip(1).Where(a => a.StartsWith('-')).ToHashSet(StringComparer.Ordinal);
            var positional = args.Skip(1).Where(a => !a.StartsWith('-')).ToArray();
            var unknownFlags = flags.Except(["--no-progress", "-q", "--quiet"]).ToArray();

            if (positional.Length is < 1 or > 2 || unknownFlags.Length > 0)
            {
                Console.Error.WriteLine($"Usage: {AppInfo.CommandName} upload <local-path> [remote-folder] [--no-progress]");
                return 2;
            }

            var showProgress = !flags.Overlaps(["--no-progress", "-q", "--quiet"]);
            var session = await account.ResumeAsync(cts.Token);
            return await UploadCommand.RunAsync(session.Files, positional[0], positional.ElementAtOrDefault(1), showProgress, cts.Token);
        }

        case "delete":
        case "rm":
        {
            var flags = commandArgs.Skip(1).Where(a => a.StartsWith('-')).ToHashSet(StringComparer.Ordinal);
            var positional = commandArgs.Skip(1).Where(a => !a.StartsWith('-')).ToArray();
            var unknownFlags = flags.Except(["--recursive", "-r", "--permanent", "--yes", "-y"]).ToArray();

            if (positional.Length == 0 || unknownFlags.Length > 0)
            {
                Console.Error.WriteLine(DeleteCommand.Usage);
                return 2;
            }

            var session = await account.ResumeAsync(cts.Token);
            return await DeleteCommand.RunAsync(
                session.Files,
                positional,
                flags.Overlaps(["--recursive", "-r"]),
                flags.Contains("--permanent"),
                flags.Overlaps(["--yes", "-y"]),
                DeleteCommand.TerminalPrompt,
                () => SyncedFolderNotes.Load(options),
                cts.Token);
        }

        case "move":
        case "mv":
        {
            var positional = commandArgs.Skip(1).Where(a => !a.StartsWith('-')).ToArray();
            if (positional.Length < 2 || commandArgs.Skip(1).Any(a => a.StartsWith('-')))
            {
                Console.Error.WriteLine(MoveCommand.Usage);
                return 2;
            }

            var session = await account.ResumeAsync(cts.Token);
            return await MoveCommand.RunAsync(session.Files, positional, () => SyncedFolderNotes.Load(options), cts.Token);
        }

        case "rename":
        case "ren":
        {
            // Not filtered for '-': a new name may start with a dash.
            var positional = commandArgs.Skip(1).ToArray();
            if (positional.Length != 2)
            {
                Console.Error.WriteLine(RenameCommand.Usage);
                return 2;
            }

            var session = await account.ResumeAsync(cts.Token);
            return await RenameCommand.RunAsync(session.Files, positional[0], positional[1], () => SyncedFolderNotes.Load(options), cts.Token);
        }

        case "mkdir":
        {
            var flags = commandArgs.Skip(1).Where(a => a.StartsWith('-')).ToHashSet(StringComparer.Ordinal);
            var positional = commandArgs.Skip(1).Where(a => !a.StartsWith('-')).ToArray();

            if (positional.Length == 0 || flags.Except(["--parents", "-p"]).Any())
            {
                Console.Error.WriteLine(MkdirCommand.Usage);
                return 2;
            }

            var session = await account.ResumeAsync(cts.Token);
            return await MkdirCommand.RunAsync(session.Files, positional, flags.Overlaps(["--parents", "-p"]), cts.Token);
        }

        case "sync":
            return await SyncCommand.RunAsync(account, args[1..], cts.Token);

        case "mcp":
            return await McpServerCommand.RunAsync(account, args[1..], cts.Token);

        case "service" when args.Length > 1 && args[1] == "run":
        {
            // What the Windows scheduled task and the macOS launchd agent run; not for use by hand.
            if (!(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) || args.Skip(2).Any(a => a != "--once"))
            {
                Console.Error.WriteLine("'service run' is what the Windows and macOS background task runs; use 'service enable'.");
                return 2;
            }

            return await BackgroundRunner.RunAsync(once: args.Contains("--once"), options, cts.Token);
        }

        case "service":
            return ServiceCommand.Run(args[1..], sessionStore, options);

        case "session":
            return SessionCommand.Run(commandArgs[1..], sessionStore);

        case "version":
        case "--version":
            Console.WriteLine($"{AppInfo.CommandName} {AppInfo.Version} ({options.AppVersion})");
            return 0;

        case "help":
        case "--help":
        case "-h":
            PrintHelp(options);
            return 0;

        default:
            Console.Error.WriteLine($"Unknown command '{command}'.");
            PrintHelp(options);
            return 2;
    }
}
catch (NotLoggedInException)
{
    Console.Error.WriteLine(CliMessages.NotLoggedIn);
    return 1;
}
catch (ServiceException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine(ServiceCommand.Usage);
    return 1;
}
catch (SyncUsageException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine(SyncCommand.Usage);
    return 2;
}
catch (Exception ex) when (ex is RemotePathNotFoundException or DownloadTargetException or UploadTargetException or SyncRootUnavailableException or SyncFolderRefusedException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
catch (ProtonDriveApiException ex)
{
    Console.Error.WriteLine(DescribeApiError(ex));
    return 1;
}
catch (ProtonApiException ex)
{
    // From the commands that still use the SDK directly (info, whoami, sync).
    Console.Error.WriteLine(DescribeApiError(ApiErrors.From(ex)));
    return 1;
}
catch (SessionProtectionException ex) when (ex.UntrustedProgram is not null)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    Console.Error.WriteLine($"Run '{AppInfo.CommandName} session encrypt' to review it and accept it.");
    return 1;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled.");
    return 130;
}
catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TimeoutException)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    if (ex.InnerException is not null)
    {
        Console.Error.WriteLine($"  Caused by: {ex.InnerException.Message}");
    }

    return 1;
}

static void ShowSignInUrl(Uri url)
{
    var opened = BrowserOpener.TryOpen(url);
    Console.WriteLine(opened
        ? "Sign in in the browser window that just opened. If none did, open this address (on any device):"
        : "Open this address in a browser (on any device) and sign in:");
    Console.WriteLine();
    Console.WriteLine($"  {url.AbsoluteUri}");
    Console.WriteLine();
    Console.WriteLine("Waiting for the sign-in to finish (up to 10 minutes; Ctrl+C cancels)...");
}

static string? GetOption(string[] args, string longName, string shortName)
{
    for (var i = 1; i < args.Length - 1; i++)
    {
        if (args[i] == longName || args[i] == shortName)
        {
            return args[i + 1];
        }
    }

    return null;
}

static string DescribeApiError(ProtonDriveApiException ex)
{
    var hint = ex.Kind switch
    {
        ProtonApiErrorKind.HumanVerificationRequired => " Human verification (CAPTCHA) was requested; this client cannot complete it yet. Try signing in via the web once, then retry later.",
        ProtonApiErrorKind.SessionEnded => $" The session has expired. Run '{AppInfo.CommandName} login' again.",
        _ => string.Empty,
    };

    return $"Proton API error {ex.Code}: {ex.Message?.TrimEnd('.')}.{hint}";
}

static void PrintHelp(ProtonDriveOptions options)
{
    // Colored headings on a terminal; plain text when piped or with NO_COLOR.
    static string H(string text) => Ansi.Heading(text);

    var name = AppInfo.CommandName;
    var notice = string.Join(Environment.NewLine, AppInfo.Disclaimer.Split('\n').Select(line => "  " + line.TrimEnd('\r')));
    Console.WriteLine($"""
        {H($"{name} {AppInfo.Version}")}: an unofficial command-line client for Proton Drive

        {H("Usage:")} {name} <command> [arguments] [options]
        Remote paths are in My files and start with /, for example /Documents/report.pdf.

        {H("Account")}
          login                       Sign in; the password, 2FA code and mailbox password are asked for
              -u, --username <name>     the account to sign in with
              -b, --browser             sign in through the browser instead, on this or another device
          whoami                      Show the signed-in account and check the session (also: status)
          logout                      Sign out and remove the saved credentials
          session status              Show where the saved login is kept and whether it is encrypted
          session encrypt             Encrypt the saved login, tied to this computer
          session decrypt             Keep the saved login as a plain file readable only by you

        {H("Files on Proton Drive")}
          ls [path]                   List a folder, one level (default: the root; also: list)
          info <path>...              Show everything known about a file or folder: size, dates,
                                      checksum, sharing, signatures and IDs (also: stat)
          download <path> <folder>    Download a file, or a folder's contents, into a local folder;
                                      the folder must be empty or not exist yet (also: get)
          upload <local-path> [path]  Upload a file or folder into an existing folder (default: the root);
                                      if any name already exists there, nothing is uploaded (also: put)
          mkdir <path>...             Create folders
              -p, --parents             also create missing parent folders; existing folders are fine
          move <source>... <dest>     Move items into a folder, or move or rename one item; nothing is
                                      ever overwritten (also: mv)
          rename <path> <new-name>    Rename a file or folder in its folder; nothing is ever overwritten
                                      (also: ren)
          delete <path>...            Move files or folders to the Proton Drive trash; asks first (also: rm)
              -r, --recursive           needed to delete a folder
              --permanent               delete permanently instead of moving to the trash
              -y, --yes                 do not ask first

        {H("Sync")}
          sync add <local-folder> <drive-folder>
                                      Start syncing a folder on this computer with a folder in My files on
                                      Proton Drive; either is created if missing. The Proton Drive folder
                                      always starts with / and uses /, on every system:
                                        Linux, macOS:  sync add ~/Proton /Backup/Laptop
                                        Windows:       sync add C:\Users\you\Proton /Backup/Laptop
          sync remove <local-folder|id>
                                      Stop syncing a folder; no files are changed
          sync list                   Show synced folders and their last sync (also: sync status)
          sync [<local-folder|id>]    Sync all folders, or one, once
              --watch                   keep syncing until stopped
              -n, --dry-run             only show what would be done
              --force                   skip the safety checks for large deletions

        {H("Background sync")}
          service enable              Keep syncing in the background: a systemd user service on Linux (also
                                      after logging out), a scheduled task on Windows or a launchd agent on
                                      macOS (while logged in)
              --timer                   sync every 15 minutes instead of continuously
          service disable             Stop background sync
          service status              Show the state of background sync

        {H("AI assistants (MCP)")}
          mcp                         Run a Model Context Protocol server on stdin/stdout, for AI clients that
                                      start it themselves; it never listens on the network
              --read-only               offer no tool that changes Proton Drive
              --root <path>             only this folder in My files, seen as /
              --local-dir <folder>      the only local folder upload and download may use (otherwise none)
              --no-content              never return file contents (no read_text_file)
              --max-read <size>         largest file read_text_file returns (default 1M)

        {H("Other")}
          version                     Show version information
          help                        Show this help

        {H("Options for all commands")}
          -q, --no-progress           No status line or progress display

        {H("Files")}
          Settings and session: {options.ConfigDirectory}
          Sync state:           {options.StateDirectory}

        {H("Notice")}
        {notice}
        """);
}
