using System.Globalization;
using System.Security.Cryptography;
using NSkyLabs.ProtonDrive.Cli.Notifications;
using NSkyLabs.ProtonDrive.Cli.Service;
using NSkyLabs.ProtonDrive.Cli.Terminal;
using NSkyLabs.ProtonDrive.Sync;
using NSkyLabs.ProtonDrive.Sync.State;
using Proton.Drive.Sdk.Nodes;
using Proton.Sdk;
using Proton.Sdk.Api;

namespace NSkyLabs.ProtonDrive.Cli.Sync;

internal sealed class SyncUsageException(string message) : Exception(message);

/// <summary>
/// <c>sync add|remove|list|status</c> manage sync pairs; <c>sync [folder] [--watch]</c> runs the sync.
/// </summary>
internal static class SyncCommand
{

    /// <summary>Exit code of <c>sync --watch</c> when the session has ended (see contrib/systemd).</summary>
    private const int SessionEndedExitCode = 3;

    /// <summary>
    /// Exit code of <c>sync --watch</c> under systemd when a new version was installed but the restart could not be
    /// requested. The unit treats it as a clean exit and always restarts on it (<c>SuccessExitStatus</c>,
    /// <c>RestartForceExitStatus</c>).
    /// </summary>
    private const int UpdatedExitCode = 75;

    public const string Usage = """
        Usage:
          protondrive sync add <local-folder> <drive-folder>
          protondrive sync remove <local-folder|id>
          protondrive sync list
          protondrive sync status
          protondrive sync [<local-folder|id>] [--watch] [--dry-run] [--force] [--no-progress]

        <local-folder> is on this computer; <drive-folder> is in My files on Proton Drive and always uses /:
          Linux, macOS:  protondrive sync add ~/Proton /Backup/Laptop
          Windows:       protondrive sync add C:\Users\you\Proton /Backup/Laptop
        """;

    public static async Task<int> RunAsync(ProtonDriveAccount account, string[] args, CancellationToken cancellationToken)
    {
        var flags = args.Where(a => a.StartsWith('-')).ToHashSet(StringComparer.Ordinal);
        var positional = args.Where(a => !a.StartsWith('-')).ToArray();

        var known = new[] { "--watch", "--dry-run", "-n", "--force", "--no-progress", "-q", "--quiet" };
        if (flags.Except(known).FirstOrDefault() is { } unknown)
        {
            throw new SyncUsageException($"Unknown option '{unknown}'.");
        }

        var store = new SyncPairStore(account.Options);
        var folders = new SyncFolders(account.Options);

        switch (positional.FirstOrDefault())
        {
            case "add":
                Expect(positional, 3);
                return await AddAsync(account, folders, positional[1], positional[2], cancellationToken).ConfigureAwait(false);

            case "remove":
            case "rm":
                Expect(positional, 2);
                return Remove(folders, positional[1]);

            case "list":
            case "ls":
                Expect(positional, 1);
                return List(store);

            case "status":
                Expect(positional, 1);
                return Status(store);

            default:
                if (positional.Length > 1)
                {
                    throw new SyncUsageException("Too many arguments.");
                }

                var showProgress = !flags.Overlaps(["--no-progress", "-q", "--quiet"]);
                var options = new SyncPassOptions { DryRun = flags.Overlaps(["--dry-run", "-n"]), Force = flags.Contains("--force") };

                return flags.Contains("--watch")
                    ? await WatchAsync(account, store, positional.FirstOrDefault(), showProgress, cancellationToken).ConfigureAwait(false)
                    : await SyncOnceAsync(account, store, positional.FirstOrDefault(), options, showProgress, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void Expect(string[] positional, int count)
    {
        if (positional.Length != count)
        {
            throw new SyncUsageException("Wrong number of arguments.");
        }
    }

    private static async Task<int> AddAsync(ProtonDriveAccount account, SyncFolders folders, string localArgument, string remoteArgument, CancellationToken cancellationToken)
    {
        SyncFolderAdded added;
        try
        {
            var session = await account.ResumeAsync(cancellationToken).ConfigureAwait(false);
            added = await folders.AddAsync(session, localArgument, remoteArgument, cancellationToken).ConfigureAwait(false);
        }
        catch (SyncFolderRefusedException ex)
        {
            throw new SyncUsageException(ex.Message);
        }

        var folder = added.Folder;
        Console.WriteLine($"Added {folder.LocalPath} {Glyphs.Sync} {folder.RemotePath} (id {folder.Id}).");
        if (added.CreatedRemoteFolder)
        {
            Console.WriteLine($"Created {folder.RemotePath} on Proton Drive.");
        }

        if (added.CreatedLocalFolder)
        {
            Console.WriteLine($"Created {folder.LocalPath}.");
        }

        if (added.BothMayHoldFiles)
        {
            Console.WriteLine("Both folders may already hold files: the first sync merges them. A file that exists on both sides "
                + "with different content is kept twice, the local copy renamed with '(conflict ...)'. "
                + $"Preview with '{AppInfo.CommandName} sync --dry-run {folder.LocalPath}'.");
        }

        Console.WriteLine($"Run '{AppInfo.CommandName} sync' to sync now, or '{AppInfo.CommandName} sync --watch' to keep it in sync.");
        return 0;
    }

    private static int Remove(SyncFolders folders, string idOrPath)
    {
        SyncFolder removed;
        try
        {
            removed = folders.Remove(idOrPath);
        }
        catch (SyncFolderNotFoundException)
        {
            throw new SyncUsageException($"No sync pair matches '{idOrPath}'. See '{AppInfo.CommandName} sync list'.");
        }

        Console.WriteLine($"Removed {removed.LocalPath} {Glyphs.Sync} {removed.RemotePath}. No files were changed on either side.");
        return 0;
    }

    private static int List(SyncPairStore store)
    {
        var pairs = store.Load();
        if (pairs.Count == 0)
        {
            Console.WriteLine($"No folders are synced. Add one with '{AppInfo.CommandName} sync add <local-folder> <drive-folder>'.");
            return 0;
        }

        foreach (var pair in pairs)
        {
            Console.WriteLine($"{pair.Id}  {ConsoleSyncObserver.Describe(pair)}");
        }

        return 0;
    }

    private static int Status(SyncPairStore store)
    {
        var pairs = store.Load();
        if (pairs.Count == 0)
        {
            return List(store);
        }

        var attention = new SyncAttention(store.Options);
        foreach (var pair in pairs)
        {
            Console.WriteLine($"{pair.Id}  {ConsoleSyncObserver.Describe(pair)}");

            if (attention.GetSummary(pair) is { } problem)
            {
                var problemText = problem.Trim();
                var prefix = pair.LocalPath + ": ";
                Console.WriteLine($"    NEEDS ATTENTION: {(problemText.StartsWith(prefix, StringComparison.Ordinal) ? problemText[prefix.Length..] : problemText)}");
            }

            if (!File.Exists(store.DatabasePath(pair)))
            {
                Console.WriteLine("    never synced");
                continue;
            }

            using var state = SyncStateStore.Open(store.DatabasePath(pair));
            var finished = state.GetMeta("last_pass_finished") is { } text
                ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                : "never";

            Console.WriteLine($"    last sync:   {finished} ({state.GetMeta("last_pass_result") ?? "no result"})");
            if (state.GetMeta(SyncEngine.LastCheckedKey) is { } checkedText)
            {
                var lastChecked = DateTimeOffset.Parse(checkedText, CultureInfo.InvariantCulture).ToLocalTime();
                Console.WriteLine($"    last checked: {lastChecked.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}");
            }
            Console.WriteLine($"    synced items: {state.CountBase()}");

            if (state.GetMeta(SyncEngine.HeldDeletionsKey) is { } heldText && int.TryParse(heldText, CultureInfo.InvariantCulture, out var held) && held > 0)
            {
                Console.WriteLine(state.GetMeta(SyncEngine.HeldSideKey) == "local"
                    ? $"    The remote folder is empty: {held} local item(s) are kept and syncing is paused until you restore them on Proton Drive or confirm their deletion."
                    : $"    {held} item(s) deleted locally are waiting for confirmation before being deleted on Proton Drive.");
                Console.WriteLine($"    Review with '{AppInfo.CommandName} sync --dry-run {pair.LocalPath}', confirm with '{AppInfo.CommandName} sync --force {pair.LocalPath}'.");
            }

            using var probe = Core.IO.FileLock.TryAcquire(store.LockPath(pair));
            if (probe is null)
            {
                Console.WriteLine("    a sync is running now");
            }
        }

        return 0;
    }

    private static IReadOnlyList<SyncPair> SelectPairs(SyncPairStore store, string? idOrPath)
    {
        var pairs = store.Load();
        if (pairs.Count == 0)
        {
            throw new SyncUsageException($"No folders are synced. Add one with '{AppInfo.CommandName} sync add <local-folder> <drive-folder>'.");
        }

        if (idOrPath is null)
        {
            return pairs;
        }

        return SyncPairStore.Find(pairs, idOrPath) is { } pair
            ? [pair]
            : throw new SyncUsageException($"No sync pair matches '{idOrPath}'. See '{AppInfo.CommandName} sync list'.");
    }

    private static async Task<int> SyncOnceAsync(ProtonDriveAccount auth, SyncPairStore store, string? idOrPath, SyncPassOptions options, bool showProgress, CancellationToken cancellationToken)
    {
        var pairs = SelectPairs(store, idOrPath);
        var reporter = new AttentionReporter(pairs, store.Options);
        var context = await ResumeAsync(auth, pairs, reporter, cancellationToken).ConfigureAwait(false);
        var observer = new ConsoleSyncObserver(showProgress, quietWhenUpToDate: false, onPassFinished: reporter.UpdateStatus);
        var engine = new SyncEngine(DriveBrowser.Create(context).Client, observer, reporter.Attention, store);

        var exitCode = 0;
        foreach (var pair in pairs)
        {
            try
            {
                var result = await engine.RunAsync(pair, options, cancellationToken).ConfigureAwait(false);
                // Held deletions need the user's attention, so cron and the timer unit report them as a failure.
                if (result.Outcome == SyncPassOutcome.Refused || result.Failed > 0 || result.HeldDeletions > 0)
                {
                    exitCode = 1;
                }
            }
            catch (Exception ex) when (ex is SyncRootUnavailableException or IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"{ConsoleSyncObserver.Describe(pair)}: {ex.Message}");
                exitCode = 1;
            }
        }

        return exitCode;
    }

    private static async Task<int> WatchAsync(ProtonDriveAccount auth, SyncPairStore store, string? idOrPath, bool showProgress, CancellationToken cancellationToken)
    {
        var underSystemd = Environment.GetEnvironmentVariable("INVOCATION_ID") is { Length: > 0 };
        var supervised = BackgroundRunner.IsSupervised;

        // In the background, no folders yet is no error: the first 'sync add' starts it.
        var pairs = idOrPath is null && (underSystemd || supervised) && store.Load().Count == 0
            ? []
            : SelectPairs(store, idOrPath);
        var reporter = new AttentionReporter(pairs, store.Options);

        AuthenticatedContext context;
        try
        {
            context = await ResumeAsync(auth, pairs, reporter, cancellationToken).ConfigureAwait(false);
        }
        catch (NotLoggedInException)
        {
            Console.Error.WriteLine(CliMessages.NotLoggedIn);
            return SessionEndedExitCode;
        }

        var observer = new ConsoleSyncObserver(showProgress, quietWhenUpToDate: true, onPassFinished: reporter.UpdateStatus);
        var engine = new SyncEngine(DriveBrowser.Create(context).Client, observer, reporter.Attention, store);
        reporter.UpdateStatus();

        Console.Error.WriteLine($"{AppInfo.CommandName} {AppInfo.Version}");
        Console.Error.WriteLine(pairs.Count == 0
            ? $"No folders to sync yet; waiting for one to be added with '{AppInfo.CommandName} sync add'."
            : $"Watching {pairs.Count} folder(s). Press Ctrl+C to stop.");
        foreach (var pair in pairs)
        {
            Console.Error.WriteLine($"  {ConsoleSyncObserver.Describe(pair)}");
        }

        // A new version installed while watching: under systemd or 'service run' (Windows, macOS), restart on it once no
        // pass is running; in a terminal, say so once and keep going.
        var updates = UpdateWatcher.Create();
        var updateNoted = false;
        bool StopForUpdate()
        {
            if (updates is null || updateNoted || !updates.IsUpdateReady())
            {
                return false;
            }

            if (underSystemd || supervised)
            {
                return true;
            }

            updateNoted = true;
            Console.Error.WriteLine($"A new version was installed ({updates.NewVersion}). Restart '{AppInfo.CommandName} sync --watch' to use it.");
            return false;
        }

        // Folders added with 'sync add' (or removed) while watching are picked up without a restart. Watching one
        // folder follows only that one.
        var folders = new SyncPairWatcher(
            store,
            pairs,
            idOrPath is null ? null : all => SyncPairStore.Find(all, idOrPath) is { } only ? [only] : []);
        void OnFoldersChanged(SyncPairChanges changes)
        {
            foreach (var removed in changes.Removed)
            {
                Console.Error.WriteLine($"No longer watching {ConsoleSyncObserver.Describe(removed)}");
            }

            foreach (var added in changes.Added)
            {
                Console.Error.WriteLine($"Now watching {ConsoleSyncObserver.Describe(added)}");
            }

            if (folders.Current.Count == 0)
            {
                Console.Error.WriteLine($"No folders to sync; waiting for one to be added with '{AppInfo.CommandName} sync add'.");
            }

            reporter.Pairs = folders.Current;
            reporter.UpdateStatus();
        }

        var service = new SyncWatchService(
            engine,
            pairs,
            new SyncWatchOptions
            {
                StopWhenIdle = StopForUpdate,
                TokenRefresh = context.TokenRefresh,
                Folders = folders,
                FoldersChanged = OnFoldersChanged,
            },
            observer);
        try
        {
            await service.RunAsync(IsFatal, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsFatal(ex))
        {
            foreach (var pair in folders.Current)
            {
                reporter.Attention.Raise(pair, SyncAttention.SessionEndedNotice);
            }

            // A distinct exit code lets the systemd unit stop restarting until the user logs in again.
            Console.Error.WriteLine($"The session has ended ({CliMessages.Describe(ex)}). Run '{AppInfo.CommandName} login', then restart the sync.");
            return SessionEndedExitCode;
        }

        if (updates?.NewVersion is { } newVersion && (underSystemd || supervised) && !cancellationToken.IsCancellationRequested)
        {
            Console.Error.WriteLine($"A new version was installed ({newVersion}); restarting on it now that no sync is running.");
            if (supervised)
            {
                // 'service run' starts the program again from its file, now the new version.
                return UpdatedExitCode;
            }

            SystemdStatus.Set($"Restarting on the new version ({newVersion})");
            if (!UpdateWatcher.RequestServiceRestart())
            {
                // systemctl runs in this unit's cgroup, so the restart it queued can stop it (and this process)
                // before it reports success. If systemd is already stopping us, the restart is under way.
                return cancellationToken.IsCancellationRequested ? 0 : UpdatedExitCode;
            }

            // systemd stops this process as part of the restart; wait for it rather than racing it.
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return 0;
            }

            return UpdatedExitCode;
        }

        Console.Error.WriteLine("Stopped.");
        return 0;
    }

    /// <summary>Resumes the session; if there is none, marks every folder as needing a new login.</summary>
    private static async Task<AuthenticatedContext> ResumeAsync(
        ProtonDriveAccount auth,
        IReadOnlyList<SyncPair> pairs,
        AttentionReporter reporter,
        CancellationToken cancellationToken)
    {
        try
        {
            return (await auth.ResumeAsync(cancellationToken).ConfigureAwait(false)).Context;
        }
        catch (NotLoggedInException)
        {
            foreach (var pair in pairs)
            {
                reporter.Attention.Raise(pair, SyncAttention.SessionEndedNotice);
            }

            throw;
        }
    }

    /// <summary>Errors that retrying will not fix: the session is gone, so the user must log in again.</summary>
    private static bool IsFatal(Exception ex) => SyncFolders.IsSessionEnded(ex);
}
