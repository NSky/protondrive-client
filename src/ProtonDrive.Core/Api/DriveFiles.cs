using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;
using Proton.Drive.Sdk.Nodes;
using Proton.Sdk;

namespace NSkyLabs.ProtonDrive;

public enum DriveItemKind
{
    Folder,
    File,

    /// <summary>A Proton Docs document or Sheets spreadsheet: it has no file content to download or read.</summary>
    Document,

    /// <summary>Something else (for example a photo album).</summary>
    Other,
}

/// <summary>A file or folder on Proton Drive.</summary>
/// <param name="Path">Its path in My files, such as <c>/Documents/report.pdf</c>.</param>
public sealed record DriveItem(string Path, string Name, DriveItemKind Kind)
{
    /// <summary>The item's ID on Proton Drive; stays the same when it is moved or renamed.</summary>
    public required string Id { get; init; }

    /// <summary>False when the name could not be decrypted; <see cref="Name"/> then describes the error.</summary>
    public bool NameDecrypted { get; init; } = true;

    public string? MediaType { get; init; }

    /// <summary>The file's size, as its uploader recorded it (or the encrypted size when it did not). Null for folders.</summary>
    public long? Size { get; init; }

    /// <summary>When the file was last modified, as its uploader recorded it; for folders, when they were created.</summary>
    public DateTimeOffset Modified { get; init; }

    public DateTimeOffset Created { get; init; }

    /// <summary>Whether the item is shared with other people or by link.</summary>
    public bool IsShared { get; init; }
}

/// <summary>One path given to <see cref="DriveFiles.CreateFoldersAsync"/>: the folders created, or why it failed.</summary>
public sealed record FolderCreation(string Path, IReadOnlyList<string> Created, MkdirProblem? Problem)
{
    public bool Succeeded => Problem is null;
}

/// <summary>One item of a move or rename: where it went, or why it could not go there.</summary>
public sealed record MovedItem(string Source, string Target, string? Error)
{
    public bool Moved => Error is null;
}

/// <summary>
/// What a move or rename did. With <see cref="Problems"/>, nothing was moved: every path and name is checked first and
/// nothing is ever overwritten.
/// </summary>
public sealed record MoveResult(IReadOnlyList<MoveProblem> Problems, IReadOnlyList<MovedItem> Items, IReadOnlyList<string> SyncNotes)
{
    public bool Succeeded => Problems.Count == 0 && Items.All(i => i.Moved);
}

/// <summary>One item of a deletion: done, or the step it failed at and why.</summary>
public sealed record DeletedItem(string Path, bool IsFolder, DeleteStep? FailedAt, string? Error)
{
    public bool Deleted => Error is null;
}

/// <summary>What a deletion did. With <see cref="Problems"/>, nothing was deleted.</summary>
public sealed record DeleteResult(IReadOnlyList<DeleteProblem> Problems, IReadOnlyList<DeletedItem> Items, IReadOnlyList<string> SyncNotes)
{
    public bool Succeeded => Problems.Count == 0 && Items.All(i => i.Deleted);
}

/// <summary>One file of an upload or download.</summary>
public sealed record TransferredFile(string RemotePath, string LocalPath, long Size, TransferFailure? Failure)
{
    public bool Succeeded => Failure is null;
}

/// <summary>
/// What an upload or download did. An upload with <see cref="Conflicts"/> sent nothing (nothing is ever overwritten);
/// with <see cref="StoppedBecause"/>, it stopped before sending any file.
/// </summary>
public sealed record TransferOutcome
{
    public IReadOnlyList<TransferredFile> Files { get; init; } = [];

    /// <summary>Upload: remote items that already have a name being uploaded, such as <c>/Docs/a.txt (file)</c>.</summary>
    public IReadOnlyList<string> Conflicts { get; init; } = [];

    /// <summary>Items not transferred, with the reason (symbolic links, special files, Proton Docs).</summary>
    public IReadOnlyList<string> Skipped { get; init; } = [];

    public int FoldersCreated { get; init; }

    public string? StoppedBecause { get; init; }

    public bool Succeeded => Conflicts.Count == 0 && StoppedBecause is null && Files.All(f => f.Succeeded);
}

/// <summary>What an upload or download reports while it runs. Calls come from several threads at once.</summary>
public interface ITransferEvents
{
    void FileStarted(string remotePath, long size);

    void FileProgress(string remotePath, long bytesSoFar);

    void Retrying(string remotePath, TimeSpan delay, string reason);

    void FileFinished(string remotePath, TransferFailure? failure);
}

/// <summary>
/// The files and folders in My files. Paths are relative to My files: <c>/Docs/a.txt</c> and <c>Docs/a.txt</c> are the
/// same. The same rules apply as on the command line: nothing is ever overwritten, everything is checked before
/// anything changes, and deletions go to the Proton Drive trash unless deleted permanently on purpose.
/// </summary>
/// <remarks>
/// Long steps report to the caller's <see cref="Core.Diagnostics.ActivityTracker"/> (see
/// <see cref="Core.Diagnostics.Activity.Track"/>). The move and delete methods take the synced folders, so their
/// results can say what the next sync does (see <c>SyncFolders.AsSyncedFolders</c> in the sync library).
/// </remarks>
public sealed class DriveFiles
{
    private readonly IDriveBackend _drive;

    internal DriveFiles(IDriveBackend drive)
    {
        _drive = drive;
    }

    /// <summary>Looking up and listing are in several of the services' views; any of them will do.</summary>
    private IMoveDrive Lookup => _drive;

    /// <summary>One level of a folder (or the file itself), folders first, then by name. Items in the trash are left out.</summary>
    public async Task<IReadOnlyList<DriveItem>> ListAsync(string path, CancellationToken cancellationToken)
    {
        var remote = RemotePath.Parse(path);
        var node = await Lookup.ResolveAsync(remote, [], cancellationToken).ConfigureAwait(false);
        if (node is not FolderNode folder)
        {
            return [ToItem(remote.ToString(), node)];
        }

        var items = new List<DriveItem>();
        await foreach (var child in Lookup.ListChildrenAsync(folder, cancellationToken).ConfigureAwait(false))
        {
            items.Add(ToItem(Combine(remote, DriveBrowser.GetName(child)), child));
        }

        return [.. items
            .OrderBy(i => i.Kind == DriveItemKind.Folder ? 0 : 1)
            .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(i => i.Name, StringComparer.Ordinal)];
    }

    /// <summary>One file or folder. Throws <see cref="RemotePathNotFoundException"/> if it does not exist.</summary>
    public async Task<DriveItem> GetItemAsync(string path, CancellationToken cancellationToken)
    {
        var remote = RemotePath.Parse(path);
        return ToItem(remote.ToString(), await Lookup.ResolveAsync(remote, [], cancellationToken).ConfigureAwait(false));
    }

    /// <summary>A UTF-8 text file's contents, up to <paramref name="maxBytes"/>, read into memory only.</summary>
    public Task<TextReadResult> ReadTextAsync(string path, long maxBytes, CancellationToken cancellationToken)
    {
        return TextFileReader.ReadAsync(_drive, RemotePath.Parse(path).ToString(), maxBytes, cancellationToken);
    }

    /// <summary>
    /// Creates folders, each path on its own. Without <paramref name="parents"/>, the parent must exist and the folder
    /// must not; with it, missing parents are created and existing folders are fine.
    /// </summary>
    public async Task<IReadOnlyList<FolderCreation>> CreateFoldersAsync(IEnumerable<string> paths, bool parents, CancellationToken cancellationToken)
    {
        var results = await new MkdirService(_drive)
            .CreateAsync([.. paths.Select(RemotePath.Parse)], parents, null, cancellationToken)
            .ConfigureAwait(false);
        return [.. results.Select(r => new FolderCreation(r.Path.ToString(), r.Created, r.Problem))];
    }

    /// <summary>
    /// Moves items into an existing folder, or one item to a new path (a rename when the folder is the same).
    /// </summary>
    public Task<MoveResult> MoveAsync(
        IEnumerable<string> sources,
        string destination,
        IReadOnlyList<SyncedFolder>? syncedFolders,
        CancellationToken cancellationToken)
    {
        return MoveAsync([.. sources.Select(RemotePath.Parse)], RemotePath.Parse(destination), MoveMode.Move, syncedFolders, cancellationToken);
    }

    /// <summary>Gives an item a new name in its folder. A name taken by anything, also a folder, is refused.</summary>
    public Task<MoveResult> RenameAsync(string path, string newName, IReadOnlyList<SyncedFolder>? syncedFolders, CancellationToken cancellationToken)
    {
        if (RenameRules.Check(newName) is { } problem)
        {
            MoveResult invalid = new([new MoveProblem(MoveProblemKind.InvalidName, RenameRules.Describe(problem, newName))], [], []);
            return Task.FromResult(invalid);
        }

        var remote = RemotePath.Parse(path);
        var target = remote.IsRoot ? RemotePath.Root : RenameRules.NewPath(remote, newName);
        return MoveAsync([remote], target, MoveMode.Rename, syncedFolders, cancellationToken);
    }

    /// <summary>Moves items to the Proton Drive trash, where they can be restored. Folders need <paramref name="recursive"/>.</summary>
    public Task<DeleteResult> TrashAsync(IEnumerable<string> paths, bool recursive, IReadOnlyList<SyncedFolder>? syncedFolders, CancellationToken cancellationToken)
    {
        return DeleteAsync(paths, recursive, permanent: false, syncedFolders, cancellationToken);
    }

    /// <summary>Deletes items for good: they go to the trash first and are then deleted from it. This cannot be undone.</summary>
    public Task<DeleteResult> DeletePermanentlyAsync(IEnumerable<string> paths, bool recursive, IReadOnlyList<SyncedFolder>? syncedFolders, CancellationToken cancellationToken)
    {
        return DeleteAsync(paths, recursive, permanent: true, syncedFolders, cancellationToken);
    }

    /// <summary>
    /// Uploads a local file, or a folder with everything in it, into an existing remote folder. If any name is taken,
    /// nothing is uploaded (see <see cref="TransferOutcome.Conflicts"/>). Throws <see cref="UploadTargetException"/>
    /// when the local path or the remote folder cannot be used.
    /// </summary>
    public async Task<TransferOutcome> UploadAsync(string localPath, string remoteFolder, ITransferEvents? events, CancellationToken cancellationToken)
    {
        var service = new UploadService(_drive);
        var request = await service.PrepareAsync(localPath, RemotePath.Parse(remoteFolder), cancellationToken).ConfigureAwait(false);
        var plan = await service.PlanAsync(request, cancellationToken).ConfigureAwait(false);
        if (!plan.CanUpload)
        {
            return new TransferOutcome { Conflicts = plan.Conflicts, Skipped = plan.Skipped };
        }

        var result = await service.ExecuteAsync(plan, new UploadEvents(events), cancellationToken).ConfigureAwait(false);
        return new TransferOutcome
        {
            Files = [.. result.Files.Select(f => new TransferredFile(f.File.RemoteDisplayPath, f.File.File.FullName, f.File.File.Length, f.Failure))],
            Skipped = plan.Skipped,
            FoldersCreated = result.FoldersCreated,
            StoppedBecause = result.StoppedBecause,
        };
    }

    /// <summary>
    /// Downloads a file into a local folder, or a folder's contents into an empty or new local folder. Nothing local is
    /// ever overwritten. Throws <see cref="DownloadTargetException"/> when the download cannot start.
    /// </summary>
    public async Task<TransferOutcome> DownloadAsync(string remotePath, string localFolder, ITransferEvents? events, CancellationToken cancellationToken)
    {
        var service = new DownloadService(_drive);
        var request = await service.PrepareAsync(RemotePath.Parse(remotePath), localFolder, cancellationToken).ConfigureAwait(false);
        var plan = await service.PlanAsync(request, cancellationToken).ConfigureAwait(false);
        var result = await service.ExecuteAsync(plan, new DownloadEvents(events), cancellationToken).ConfigureAwait(false);
        return new TransferOutcome
        {
            Files = [.. result.Files.Select(f => new TransferredFile(f.File.RemotePath, f.File.LocalPath, f.File.ExpectedSize, f.Failure))],
            Skipped = plan.Skipped,
            FoldersCreated = plan.FoldersToCreate.Count,
        };
    }

    private async Task<MoveResult> MoveAsync(
        IReadOnlyList<RemotePath> sources,
        RemotePath destination,
        MoveMode mode,
        IReadOnlyList<SyncedFolder>? syncedFolders,
        CancellationToken cancellationToken)
    {
        var service = new MoveService(_drive);
        var plan = await service.PlanAsync(sources, destination, mode, cancellationToken).ConfigureAwait(false);
        if (!plan.CanMove)
        {
            return new MoveResult(plan.Problems, [], []);
        }

        var notes = MoveService.GetSyncNotes(plan, syncedFolders ?? []).ToList();
        var results = await service.ExecuteAsync(plan, null, cancellationToken).ConfigureAwait(false);
        return new MoveResult([], [.. results.Select(r => new MovedItem(r.Item.Source.ToString(), r.Item.Target, r.Error))], notes);
    }

    private async Task<DeleteResult> DeleteAsync(
        IEnumerable<string> paths,
        bool recursive,
        bool permanent,
        IReadOnlyList<SyncedFolder>? syncedFolders,
        CancellationToken cancellationToken)
    {
        var service = new DeleteService(_drive);
        var plan = await service.PlanAsync([.. paths.Select(RemotePath.Parse)], recursive, permanent, cancellationToken).ConfigureAwait(false);
        if (!plan.CanDelete)
        {
            return new DeleteResult(plan.Problems, [], []);
        }

        var notes = DeleteService.GetSyncNotes(plan, syncedFolders ?? []).ToList();
        var results = await service.ExecuteAsync(plan, cancellationToken).ConfigureAwait(false);
        return new DeleteResult([], [.. results.Select(r => new DeletedItem(r.Item.Path.ToString(), r.Item.IsFolder, r.FailedAt, r.Error))], notes);
    }

    internal static DriveItem ToItem(string path, Node node)
    {
        var name = DriveBrowser.GetName(node);
        var created = new DateTimeOffset(DateTime.SpecifyKind(node.CreationTime, DateTimeKind.Utc));
        var item = new DriveItem(path, name, DriveItemKind.Other)
        {
            Id = node.Uid.ToString(),
            NameDecrypted = node.Name.IsSuccess,
            Created = created,
            Modified = created,
            IsShared = node.IsShared || node.IsSharedByUrl,
        };

        return node switch
        {
            FolderNode => item with { Kind = DriveItemKind.Folder },
            FileNode file => item with
            {
                Kind = file.MediaType is "application/vnd.proton.doc" or "application/vnd.proton.sheet" ? DriveItemKind.Document : DriveItemKind.File,
                MediaType = file.MediaType,
                Size = file.ActiveRevision.ClaimedSize ?? file.ActiveRevision.StorageSize,
                Modified = file.ActiveRevision.ClaimedModificationTime
                    ?? new DateTimeOffset(DateTime.SpecifyKind(file.ActiveRevision.CreationTime, DateTimeKind.Utc)),
            },
            _ => item,
        };
    }

    private static string Combine(RemotePath folder, string name) => folder.IsRoot ? "/" + name : $"{folder}/{name}";

    private sealed class UploadEvents(ITransferEvents? events) : IUploadObserver
    {
        public void FoldersCreated(int count)
        {
        }

        public object? FileStarted(FileToUpload file)
        {
            events?.FileStarted(file.RemoteDisplayPath, file.File.Length);
            return file.RemoteDisplayPath;
        }

        public void Progress(object? token, long uploadedBytes) => events?.FileProgress((string)token!, uploadedBytes);

        public void Retrying(FileToUpload file, TimeSpan delay, string reason) => events?.Retrying(file.RemoteDisplayPath, delay, reason);

        public void FileFinished(object? token, FileToUpload file, TransferFailure? failure) => events?.FileFinished(file.RemoteDisplayPath, failure);
    }

    private sealed class DownloadEvents(ITransferEvents? events) : IDownloadObserver
    {
        public object? FileStarted(FileToDownload file)
        {
            events?.FileStarted(file.RemotePath, file.ExpectedSize);
            return file.RemotePath;
        }

        public void Progress(object? token, long downloadedBytes) => events?.FileProgress((string)token!, downloadedBytes);

        public void Retrying(FileToDownload file, TimeSpan delay, string reason) => events?.Retrying(file.RemotePath, delay, reason);

        public void FileFinished(object? token, FileToDownload file, TransferFailure? failure) => events?.FileFinished(file.RemotePath, failure);
    }
}
