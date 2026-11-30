using NSkyLabs.ProtonDrive.Core;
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
}

/// <summary>A folder name or ID that matches no synced folder.</summary>
public sealed class SyncFolderNotFoundException(string idOrPath) : Exception($"No synced folder matches '{idOrPath}'.")
{
    public string IdOrPath { get; } = idOrPath;
}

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

    /// <summary>The synced folders as the file methods take them, so moves and deletions can say what the next sync does.</summary>
    public IReadOnlyList<SyncedFolder> AsSyncedFolders() => [.. _store.Load().Select(p => p.ToSyncedFolder())];

    /// <summary>
    /// Syncs one folder once. Throws <see cref="SyncFolderNotFoundException"/> if no synced folder has that ID or local
    /// path. Long steps report to the caller's activity tracker (see <c>Activity.Track</c>).
    /// </summary>
    public async Task<SyncRunResult> RunOnceAsync(
        ProtonDriveSession session,
        string idOrLocalPath,
        SyncRunOptions? options,
        ISyncEvents? events,
        CancellationToken cancellationToken)
    {
        var pair = SyncPairStore.Find(_store.Load(), idOrLocalPath) ?? throw new SyncFolderNotFoundException(idOrLocalPath);
        var folder = ToFolder(pair);

        var engine = new SyncEngine(
            DriveBrowser.Create(session.Context).Client,
            new EventsObserver(folder, events),
            new SyncAttention(_store.Options),
            _store);

        var result = await engine.RunAsync(
            pair,
            new SyncPassOptions { DryRun = options?.DryRun ?? false, Force = options?.Force ?? false },
            cancellationToken).ConfigureAwait(false);

        return new SyncRunResult(
            folder,
            Enum.Parse<SyncOutcome>(result.Outcome.ToString()),
            result.Succeeded,
            result.Failed,
            result.HeldDeletions,
            result.Message);
    }

    private static SyncFolder ToFolder(SyncPair pair) => new(pair.Id, pair.LocalPath, pair.RemotePath, pair.CreatedAt);

    internal static SyncChange ToChange(SyncAction action) =>
        new(Enum.Parse<SyncChangeKind>(action.Kind.ToString()), action.Path, action.TargetPath);

    /// <summary>Passes the engine's reports on in the public types.</summary>
    private sealed class EventsObserver(SyncFolder folder, ISyncEvents? events) : ISyncObserver
    {
        public void PassStarted(SyncPair pair)
        {
        }

        public void Warning(SyncPair pair, string message) => events?.Warning(folder, message);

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

        public void ActionSucceeded(SyncAction action, string? note = null) => events?.ChangeDone(folder, ToChange(action));

        public void ActionFailed(SyncAction action, Exception error) => events?.ChangeFailed(folder, ToChange(action), error.Message);

        public void PassFinished(SyncPair pair, SyncPassResult result)
        {
        }
    }
}
