using System.Security.Cryptography;
using NSkyLabs.ProtonDrive.Core;
using NSkyLabs.ProtonDrive.Core.Auth;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;
using NSkyLabs.ProtonDrive.Sync;

namespace NSkyLabs.ProtonDrive;

/// <summary>A local folder kept in sync with a folder on Proton Drive.</summary>
/// <param name="Id">A short ID; also accepted wherever a folder is named.</param>
/// <param name="RemotePath">The remote folder's path when the folder was added (for display; it may have moved since).</param>
public sealed record SyncFolder(string Id, string LocalPath, string RemotePath, DateTimeOffset CreatedAt)
{
    /// <summary>A one-line summary when the folder needs the user's attention (see the notice file in it); otherwise null.</summary>
    public string? Attention { get; init; }
}

public enum SyncOutcome
{
    /// <summary>Nothing changed on either side.</summary>
    UpToDate,

    /// <summary>A quick check found no changes, so the folders were not compared.</summary>
    NotChecked,

    /// <summary>The changes were applied; some may have failed (see the counts).</summary>
    Completed,

    /// <summary>Only the plan was made (<see cref="SyncRunOptions.DryRun"/>).</summary>
    DryRun,

    /// <summary>Another process is syncing this folder.</summary>
    Busy,

    /// <summary>A safety check refused the plan (one side suddenly empty): nothing was changed.</summary>
    Refused,
}

public sealed record SyncRunOptions
{
    /// <summary>Only work out what would be done.</summary>
    public bool DryRun { get; init; }

    /// <summary>Apply deletions that the safety checks would hold back (many at once, or a side suddenly empty).</summary>
    public bool Force { get; init; }
}

/// <param name="HeldDeletions">Deletions held back for confirmation (<see cref="SyncRunOptions.Force"/>).</param>
/// <param name="Message">Why the pass was refused or held deletions back, when it was.</param>
public sealed record SyncRunResult(SyncFolder Folder, SyncOutcome Outcome, int Succeeded, int Failed, int HeldDeletions, string? Message);

/// <summary>What a sync changes for one item.</summary>
public enum SyncChangeKind
{
    MoveLocal,
    RenameLocalForConflict,
    TrashRemoteEarly,
    TrashLocalEarly,
    CreateLocalFolder,
    CreateRemoteFolder,
    MoveRemote,
    Download,
    UploadNew,
    UploadRevision,
    ResolveFileConflict,
    TrashLocal,
    TrashRemote,
    RecordBase,
    ForgetBase,
}

/// <param name="Path">The item's path inside the synced folder, such as <c>Photos/2024/a.jpg</c>.</param>
/// <param name="TargetPath">For moves: where the item goes.</param>
public sealed record SyncChange(SyncChangeKind Kind, string Path, string? TargetPath);

/// <summary>What a sync pass reports while it runs. Calls may come from several threads.</summary>
public interface ISyncEvents
{
    void Warning(SyncFolder folder, string message);

    void ChangeDone(SyncFolder folder, SyncChange change);

    void ChangeFailed(SyncFolder folder, SyncChange change, string error);

    /// <summary>A pass over one folder ended, also when it found nothing to do.</summary>
    void PassFinished(SyncRunResult result);
}

/// <summary>A folder name or ID that matches no synced folder.</summary>
public sealed class SyncFolderNotFoundException(string idOrPath) : Exception($"No synced folder matches '{idOrPath}'.")
{
    public string IdOrPath { get; } = idOrPath;
}

/// <summary>Why a folder cannot be synced.</summary>
public enum SyncFolderRefusal
{
    /// <summary>The local folder is the root of the file system.</summary>
    FileSystemRoot,

    /// <summary>The local path is a file.</summary>
    LocalIsAFile,

    /// <summary>The local folder is inside, or holds, the app's own config or state folder.</summary>
    OverlapsAppFolder,

    /// <summary>The local folder is inside, or holds, a folder that is already synced.</summary>
    OverlapsSyncedFolder,

    /// <summary>The remote folder is inside, or holds, a remote folder that is already synced.</summary>
    OverlapsSyncedRemoteFolder,

    /// <summary>The remote path, or a folder on the way to it, is a file.</summary>
    RemoteNotAFolder,

    /// <summary>The remote folder is already synced (under another path, after a move).</summary>
    AlreadySynced,
}

/// <summary>A folder that cannot be synced: nothing was added. <see cref="Path"/> is the path the refusal is about.</summary>
public sealed class SyncFolderRefusedException(SyncFolderRefusal refusal, string path, string message) : Exception(message)
{
    public SyncFolderRefusal Refusal { get; } = refusal;

    public string Path { get; } = path;
}

/// <summary>What adding a synced folder did.</summary>
/// <param name="CreatedRemoteFolder">The remote folder (or one of its parents) did not exist and was created.</param>
/// <param name="CreatedLocalFolder">The local folder did not exist and was created.</param>
/// <param name="BothMayHoldFiles">
/// Both folders existed and the local one is not empty: the first sync merges them, keeping both versions of a file that
/// differs.
/// </param>
public sealed record SyncFolderAdded(SyncFolder Folder, bool CreatedRemoteFolder, bool CreatedLocalFolder, bool BothMayHoldFiles);

/// <summary>
/// The user's synced folders (<c>sync.json</c> in <see cref="ProtonDriveOptions.ConfigDirectory"/>), and running a
/// sync pass for one of them. The same rules apply as on the command line: nothing is deleted permanently, Proton
/// Drive is the reference copy, and deletions that look like an accident wait for confirmation.
/// </summary>
public sealed class SyncFolders
{
    private readonly SyncPairStore _store;

    public SyncFolders(ProtonDriveOptions options)
    {
        _store = new SyncPairStore(options);
    }

    public IReadOnlyList<SyncFolder> List()
    {
        var attention = new SyncAttention(_store.Options);
        return [.. _store.Load().Select(p => ToFolder(p) with { Attention = attention.GetSummary(p) })];
    }

    /// <summary>
    /// Starts syncing <paramref name="localPath"/> with <paramref name="remotePath"/> in My files, creating either
    /// folder if it is missing. Nothing is synced yet: run a pass to do that. Throws
    /// <see cref="SyncFolderRefusedException"/> when the folders cannot be synced, for example because one overlaps a
    /// synced folder: a file would then be synced twice.
    /// </summary>
    public Task<SyncFolderAdded> AddAsync(ProtonDriveSession session, string localPath, string remotePath, CancellationToken cancellationToken) => ApiErrors.Translate(() =>
        AddAsync(session.Backend, localPath, remotePath, cancellationToken));

    internal async Task<SyncFolderAdded> AddAsync(IDriveBackend drive, string localArgument, string remoteArgument, CancellationToken cancellationToken)
    {
        var localPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(localArgument));
        if (Path.GetPathRoot(localPath) == localPath)
        {
            throw new SyncFolderRefusedException(SyncFolderRefusal.FileSystemRoot, localPath, "Refusing to sync the file system root.");
        }

        if (File.Exists(localPath))
        {
            throw new SyncFolderRefusedException(SyncFolderRefusal.LocalIsAFile, localPath, $"{localPath} is a file, not a folder.");
        }

        foreach (var appDirectory in new[] { _store.Options.ConfigDirectory, _store.Options.StateDirectory })
        {
            if (IsSameOrInside(localPath, appDirectory) || IsSameOrInside(appDirectory, localPath))
            {
                throw new SyncFolderRefusedException(
                    SyncFolderRefusal.OverlapsAppFolder, appDirectory, $"{localPath} overlaps this app's own folder {appDirectory}.");
            }
        }

        var remote = RemotePath.Parse(remoteArgument);
        var remoteDisplay = remote.ToString();

        // Checked before anything is created, and again under the lock, in case another process added a folder meanwhile.
        CheckOverlaps(_store.Load(), localPath, remoteDisplay, rootUid: null);

        var (rootUid, createdRemote) = await GetOrCreateRemoteFolderAsync(drive, remote, cancellationToken).ConfigureAwait(false);

        return _store.Update(pairs =>
        {
            CheckOverlaps(pairs, localPath, remoteDisplay, rootUid);

            var localExisted = Directory.Exists(localPath);
            Directory.CreateDirectory(localPath);
            var localHasContent = Directory.EnumerateFileSystemEntries(localPath).Any();

            var pair = new SyncPair
            {
                Id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4)),
                LocalPath = localPath,
                RemotePath = remoteDisplay,
                RemoteRootUid = rootUid,
            };
            pairs.Add(pair);

            return new SyncFolderAdded(ToFolder(pair), createdRemote, !localExisted, localHasContent && !createdRemote);
        });
    }

    /// <summary>
    /// Stops syncing a folder and forgets its sync state. No files are changed on either side. Throws
    /// <see cref="SyncFolderNotFoundException"/> if no synced folder has that ID or local path.
    /// </summary>
    public SyncFolder Remove(string idOrLocalPath)
    {
        var removed = _store.Update(pairs =>
        {
            var pair = SyncPairStore.Find(pairs, idOrLocalPath);
            if (pair is not null)
            {
                pairs.Remove(pair);
            }

            return pair;
        }) ?? throw new SyncFolderNotFoundException(idOrLocalPath);

        // A folder that was never synced has no state yet (File.Delete throws when the folder is missing). On Windows a
        // file another process holds open (a sync still running on this folder) cannot be deleted; the folder is
        // removed all the same, and the leftover files are never used again: each folder added gets a new ID.
        if (Directory.Exists(_store.Options.SyncStateDirectory))
        {
            foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
            {
                TryDelete(_store.DatabasePath(removed) + suffix);
            }

            TryDelete(_store.LockPath(removed));
        }

        new SyncAttention(_store.Options).Clear(removed);
        return ToFolder(removed);
    }

    /// <summary>The synced folders as the file methods take them, so moves and deletions can say what the next sync does.</summary>
    public IReadOnlyList<SyncedFolder> AsSyncedFolders() => [.. _store.Load().Select(p => p.ToSyncedFolder())];

    /// <summary>
    /// Syncs one folder once. Throws <see cref="SyncFolderNotFoundException"/> if no synced folder has that ID or local
    /// path. Long steps report to the caller's activity tracker (see <c>Activity.Track</c>).
    /// </summary>
    public Task<SyncRunResult> RunOnceAsync(
        ProtonDriveSession session,
        string idOrLocalPath,
        SyncRunOptions? options,
        ISyncEvents? events,
        CancellationToken cancellationToken) => ApiErrors.Translate(async () =>
    {
        var pair = SyncPairStore.Find(_store.Load(), idOrLocalPath) ?? throw new SyncFolderNotFoundException(idOrLocalPath);
        var folder = ToFolder(pair);

        var engine = new SyncEngine(
            DriveBrowser.Create(session.Context).Client,
            new EventsObserver(events),
            new SyncAttention(_store.Options),
            _store);

        var result = await engine.RunAsync(
            pair,
            new SyncPassOptions { DryRun = options?.DryRun ?? false, Force = options?.Force ?? false },
            cancellationToken).ConfigureAwait(false);

        return ToResult(folder, result);
    });

    /// <summary>
    /// Keeps folders in sync until <paramref name="cancellationToken"/> is cancelled: it reacts to local changes, checks
    /// Proton Drive for changes every 30 seconds and compares everything every 15 minutes. Passing no IDs watches every
    /// synced folder, including folders added while it runs; folders removed while it runs stop being watched. Failures that a retry may fix are reported through <paramref name="events"/> and retried; when
    /// the session has ended, the folders are marked as needing attention and <see cref="NotLoggedInException"/> is
    /// thrown.
    /// </summary>
    public Task WatchAsync(
        ProtonDriveSession session,
        IReadOnlyList<string>? idsOrLocalPaths,
        ISyncEvents? events,
        CancellationToken cancellationToken) => ApiErrors.Translate(async () =>
    {
        var all = _store.Load();
        List<SyncPair> pairs = idsOrLocalPaths is null or { Count: 0 }
            ? [.. all]
            : [.. idsOrLocalPaths.Select(id => SyncPairStore.Find(all, id) ?? throw new SyncFolderNotFoundException(id)).Distinct()];

        var attention = new SyncAttention(_store.Options);
        var observer = new EventsObserver(events);
        var engine = new SyncEngine(DriveBrowser.Create(session.Context).Client, observer, attention, _store);
        var ids = pairs.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var folders = new SyncPairWatcher(
            _store,
            pairs,
            idsOrLocalPaths is null or { Count: 0 } ? null : current => [.. current.Where(p => ids.Contains(p.Id))]);
        var service = new SyncWatchService(
            engine,
            pairs,
            new SyncWatchOptions { TokenRefresh = session.Context.TokenRefresh, Folders = folders },
            observer);

        try
        {
            await service.RunAsync(IsSessionEnded, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsSessionEnded(ex))
        {
            foreach (var pair in folders.Current)
            {
                attention.Raise(pair, SyncAttention.SessionEndedNotice);
            }

            throw new NotLoggedInException();
        }
    });

    /// <summary>Errors that retrying will not fix: the session is gone, so the user must log in again.</summary>
    internal static bool IsSessionEnded(Exception ex) =>
        ex is NotLoggedInException || ApiErrors.IsSessionEnded(ex);

    private static SyncRunResult ToResult(SyncFolder folder, SyncPassResult result) => new(
        folder,
        Enum.Parse<SyncOutcome>(result.Outcome.ToString()),
        result.Succeeded,
        result.Failed,
        result.HeldDeletions,
        result.Message);

    private static void CheckOverlaps(IEnumerable<SyncPair> pairs, string localPath, string remotePath, string? rootUid)
    {
        foreach (var pair in pairs)
        {
            if (IsSameOrInside(localPath, pair.LocalPath) || IsSameOrInside(pair.LocalPath, localPath))
            {
                throw new SyncFolderRefusedException(
                    SyncFolderRefusal.OverlapsSyncedFolder, pair.LocalPath, $"{localPath} overlaps the synced folder {pair.LocalPath}.");
            }

            if (IsSameOrInsideRemote(remotePath, pair.RemotePath) || IsSameOrInsideRemote(pair.RemotePath, remotePath))
            {
                throw new SyncFolderRefusedException(
                    SyncFolderRefusal.OverlapsSyncedRemoteFolder, pair.RemotePath, $"{remotePath} overlaps the synced remote folder {pair.RemotePath}.");
            }

            if (rootUid is not null && pair.RemoteRootUid == rootUid)
            {
                throw new SyncFolderRefusedException(SyncFolderRefusal.AlreadySynced, pair.LocalPath, $"{remotePath} is already synced.");
            }
        }
    }

    /// <summary>The remote folder's ID, creating it and any missing parents; a file on the way is refused, never replaced.</summary>
    private static async Task<(string Uid, bool Created)> GetOrCreateRemoteFolderAsync(IDriveBackend drive, RemotePath path, CancellationToken cancellationToken)
    {
        var created = false;
        if (!path.IsRoot)
        {
            var results = await new MkdirService(drive).CreateAsync([path], parents: true, null, cancellationToken).ConfigureAwait(false);
            var result = results.Single();
            if (result.Problem is { } problem)
            {
                var message = problem.Kind == MkdirProblemKind.IsAFile ? $"{problem.Path} is a file, not a folder." : problem.Message;
                throw new SyncFolderRefusedException(SyncFolderRefusal.RemoteNotAFolder, problem.Path, message);
            }

            created = result.Created.Count > 0;
        }

        var folder = await ((IMkdirDrive)drive).ResolveAsync(path, [], cancellationToken).ConfigureAwait(false);
        return (folder.Uid.ToString(), created);
    }

    /// <summary>
    /// Whether <paramref name="path"/> is <paramref name="folder"/> or inside it (local paths, both full). A first part
    /// that only starts with two dots (<c>..data</c>) is a folder inside; only <c>..</c> itself leads out. On Windows
    /// the relative path uses <c>\</c>, and on another drive it is the full path.
    /// </summary>
    internal static bool IsSameOrInside(string path, string folder)
    {
        var relative = Path.GetRelativePath(folder, path);
        if (relative == ".")
        {
            return true;
        }

        var first = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return first != ".." && !Path.IsPathRooted(relative);
    }

    internal static bool IsSameOrInsideRemote(string path, string folder)
    {
        return folder == "/" || path == folder || path.StartsWith(folder.TrimEnd('/') + "/", StringComparison.Ordinal);
    }

    private static SyncFolder ToFolder(SyncPair pair) => new(pair.Id, pair.LocalPath, pair.RemotePath, pair.CreatedAt);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left behind; see Remove.
        }
    }

    internal static SyncChange ToChange(SyncAction action) =>
        new(Enum.Parse<SyncChangeKind>(action.Kind.ToString()), action.Path, action.TargetPath);

    /// <summary>
    /// Passes the engine's reports on in the public types. Passes run one at a time (also when watching), so the
    /// changes reported belong to the folder of the last pass started.
    /// </summary>
    private sealed class EventsObserver(ISyncEvents? events) : ISyncObserver
    {
        private SyncFolder? _folder;

        private SyncFolder Folder => Volatile.Read(ref _folder)!;

        public void PassStarted(SyncPair pair) => Volatile.Write(ref _folder, ToFolder(pair));

        public void Warning(SyncPair pair, string message) => events?.Warning(ToFolder(pair), message);

        public void Recovered(SyncPair pair, string message)
        {
        }

        public void DeletionsHeld(SyncPair pair, SafetyDecision decision)
        {
        }

        public void PlanReady(SyncPair pair, SyncPlan plan, bool dryRun)
        {
        }

        public Action<long> TransferStarted(SyncAction action) => _ => { };

        public void ActionSucceeded(SyncAction action, string? note = null) => events?.ChangeDone(Folder, ToChange(action));

        public void ActionFailed(SyncAction action, Exception error) => events?.ChangeFailed(Folder, ToChange(action), error.Message);

        public void PassFinished(SyncPair pair, SyncPassResult result) => events?.PassFinished(ToResult(ToFolder(pair), result));
    }
}
