using NSkyLabs.ProtonDrive.Core.Diagnostics;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.IO;
using Proton.Drive.Sdk.Nodes;
using Proton.Sdk;

namespace NSkyLabs.ProtonDrive.Core.Files;

/// <summary>A download was refused before anything was written: <see cref="Refusal"/> says why, <see cref="Path"/> what.</summary>
public sealed class DownloadTargetException(DownloadRefusal refusal, string path, string message) : Exception(message)
{
    public DownloadRefusal Refusal { get; } = refusal;

    public string Path { get; } = path;
}

/// <summary>The parts of Proton Drive a download needs: <see cref="SdkDrive"/> in the app, an in-memory tree in tests.</summary>
internal interface IDownloadDrive
{
    /// <summary>Like <see cref="DriveBrowser.ResolveAsync"/>: the node, and the folders walked through (root to parent).</summary>
    Task<Node> ResolveAsync(RemotePath path, List<Node> ancestors, CancellationToken cancellationToken);

    /// <summary>Like <see cref="RemoteTreeWalker.WalkAsync"/>: every item under the root, parents first, one call at a time.</summary>
    Task WalkAsync<TContext>(FolderNode root, TContext rootContext, Func<Node, TContext, TContext?> visit, CancellationToken cancellationToken)
        where TContext : class;

    /// <summary>Writes a file's content to the stream, retrying where the transfer can be resumed.</summary>
    Task DownloadFileAsync(DownloadFileRequest request, CancellationToken cancellationToken);
}

/// <param name="OnProgress">Called with the bytes written so far.</param>
/// <param name="OnRetry">Called before a retry: the delay, and the error that paused the transfer.</param>
internal sealed record DownloadFileRequest(FileNode File, Stream Output, Action<long> OnProgress, Action<TimeSpan, Exception> OnRetry);

/// <summary>What the download reports while it runs; the command shows it (progress display, log lines).</summary>
internal interface IDownloadObserver
{
    /// <summary>A file starts; the returned object comes back in the other calls for that file.</summary>
    object? FileStarted(FileToDownload file);

    void Progress(object? token, long downloadedBytes);

    void Retrying(FileToDownload file, TimeSpan delay, string reason);

    void FileFinished(object? token, FileToDownload file, TransferFailure? failure);
}

/// <summary>A resolved remote item and the checked local folder it goes into.</summary>
internal sealed record DownloadRequest(RemotePath RemotePath, Node Node, string LocalFolder);

internal sealed record FileToDownload(FileNode Node, string RemotePath, string LocalPath)
{
    public long ExpectedSize => Node.ActiveRevision.ClaimedSize ?? Node.ActiveRevision.StorageSize;
}

/// <summary>What a download would do. Making it changes nothing on disk; <see cref="DownloadService.ExecuteAsync"/> does.</summary>
internal sealed class DownloadPlan
{
    public required string LocalFolder { get; init; }

    /// <summary>
    /// Where <see cref="LocalFolder"/> led when planning, links followed, or null if it did not exist; writing is
    /// refused if it leads elsewhere by then.
    /// </summary>
    public required string? LocalFolderTarget { get; init; }

    /// <summary>Local folders to create, parents first (empty remote folders included).</summary>
    public List<string> FoldersToCreate { get; } = [];

    /// <summary>The files, in remote path order.</summary>
    public List<FileToDownload> Files { get; } = [];

    /// <summary>Remote items that are not downloaded, with the reason.</summary>
    public List<string> Skipped { get; } = [];

    public long TotalBytes => Files.Sum(f => f.ExpectedSize);
}

/// <summary>One file of a download: <see cref="Failure"/> is null when it was downloaded.</summary>
internal sealed record DownloadFileResult(FileToDownload File, TransferFailure? Failure)
{
    public string? Error => Failure?.Message;
}

internal sealed record DownloadResult(IReadOnlyList<DownloadFileResult> Files)
{
    public int Failed => Files.Count(f => f.Error is not null);

    public int Succeeded => Files.Count - Failed;
}

/// <summary>
/// Downloads a file, or a folder's contents, from Proton Drive into a local folder, without printing anything:
/// the CLI's <c>DownloadCommand</c> and the MCP server show the results.
/// </summary>
/// <remarks>
/// <para>Nothing local is ever overwritten. A file goes into the folder (created if missing) and is refused if its
/// name is taken. A folder's contents go only into an empty or new folder.</para>
/// <para>Remote names cannot escape the folder: they are turned into safe local names (<see cref="LocalNames"/>), each
/// path is checked to be inside it, and names that end up the same get " (2)", " (3)" and so on.</para>
/// <para>Nothing is written through a symbolic link put in place after planning. The local folder may be a link the
/// user chose (macOS's <c>/tmp</c>, a folder on another disk), but it must lead where it led when planning; and every
/// folder the plan creates must still be missing, since a folder download only goes into an empty or new folder.
/// Single files are checked the same way (<see cref="PlanSingleFile"/>, <see cref="DownloadFileAsync"/>).</para>
/// <para>Each file is written as <c>*.protondrive-part</c> and renamed when complete, never over an existing file, so an
/// interrupted download never leaves a truncated file; the part file is removed on failure. Proton Docs and Sheets
/// have no content and are skipped.</para>
/// </remarks>
internal sealed class DownloadService(IDownloadDrive drive)
{
    internal const int MaxParallelFiles = 4;
    internal const string PartialSuffix = ".protondrive-part";

    private static readonly HashSet<string> ContentlessMediaTypes = new(StringComparer.Ordinal)
    {
        "application/vnd.proton.doc",
        "application/vnd.proton.sheet",
    };

    /// <summary>
    /// Checks the local folder and resolves the remote item. Throws <see cref="DownloadTargetException"/> if the folder
    /// cannot be used, and <see cref="RemotePathNotFoundException"/> if the item does not exist.
    /// </summary>
    public async Task<DownloadRequest> PrepareAsync(RemotePath remotePath, string localFolderArgument, CancellationToken cancellationToken)
    {
        var localFolder = ValidateLocalFolder(localFolderArgument);
        var node = await drive.ResolveAsync(remotePath, [], cancellationToken).ConfigureAwait(false);

        if (node is FolderNode && Directory.Exists(localFolder) && Directory.EnumerateFileSystemEntries(localFolder).Any())
        {
            throw new DownloadTargetException(DownloadRefusal.LocalFolderNotEmpty, localFolder, $"{localFolder} is not empty. Folders can only be downloaded into an empty or new folder.");
        }

        if (node is not (FileNode or FolderNode))
        {
            throw new DownloadTargetException(DownloadRefusal.UnsupportedItem, remotePath.ToString(), $"{remotePath}: this kind of item cannot be downloaded");
        }

        return new DownloadRequest(remotePath, node, localFolder);
    }

    internal static string ValidateLocalFolder(string argument)
    {
        if (string.IsNullOrWhiteSpace(argument))
        {
            throw new DownloadTargetException(DownloadRefusal.LocalFolderEmpty, argument, "The local folder must not be empty.");
        }

        var fullPath = Path.GetFullPath(argument);
        if (Path.GetPathRoot(fullPath) == fullPath)
        {
            throw new DownloadTargetException(DownloadRefusal.FileSystemRoot, fullPath, $"Refusing to use the file system root ({fullPath}) as the download folder.");
        }

        if (File.Exists(fullPath))
        {
            throw new DownloadTargetException(DownloadRefusal.LocalFolderIsAFile, fullPath, $"{fullPath} is a file, not a folder.");
        }

        return fullPath;
    }

    /// <summary>Works out every local path, changing nothing. Throws <see cref="DownloadTargetException"/> if a single file cannot be downloaded.</summary>
    public async Task<DownloadPlan> PlanAsync(DownloadRequest request, CancellationToken cancellationToken)
    {
        return request.Node switch
        {
            FileNode file => PlanSingleFile(file, request.RemotePath, request.LocalFolder),
            FolderNode folder => await PlanFolderAsync(folder, request.RemotePath, request.LocalFolder, cancellationToken).ConfigureAwait(false),
            _ => throw new DownloadTargetException(DownloadRefusal.UnsupportedItem, request.RemotePath.ToString(), $"{request.RemotePath}: this kind of item cannot be downloaded"),
        };
    }

    /// <summary>Creates the folders, then downloads the files several at once. The results are in the plan's order.</summary>
    public async Task<DownloadResult> ExecuteAsync(DownloadPlan plan, IDownloadObserver observer, CancellationToken cancellationToken)
    {
        // Refused if it now leads somewhere else: a link put in place of a real folder, a link changed, or a link
        // where nothing was. A folder that appeared, or disappeared, as a plain folder is fine.
        var target = FolderTarget(plan.LocalFolder);
        if (target is not null && target != plan.LocalFolderTarget
            && (plan.LocalFolderTarget is not null || new DirectoryInfo(plan.LocalFolder).LinkTarget is not null))
        {
            throw new DownloadTargetException(DownloadRefusal.LocalFolderChanged, plan.LocalFolder, $"{plan.LocalFolder} changed since the download was planned: it now leads to {target}.");
        }

        Directory.CreateDirectory(plan.LocalFolder);
        foreach (var folder in plan.FoldersToCreate)
        {
            LocalNames.EnsureInside(plan.LocalFolder, folder);

            // Planned into an empty or new folder, so anything here now, a symbolic link above all, appeared since.
            if (Path.Exists(folder) || new DirectoryInfo(folder).LinkTarget is not null)
            {
                throw new DownloadTargetException(DownloadRefusal.LocalFolderChanged, folder, $"{folder} appeared since the download was planned.");
            }

            Directory.CreateDirectory(folder);
        }

        var results = new DownloadFileResult[plan.Files.Count];
        await Parallel.ForEachAsync(
            plan.Files.Select((file, index) => (file, index)),
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelFiles, CancellationToken = cancellationToken },
            async (entry, ct) =>
            {
                var (file, index) = entry;
                var token = observer.FileStarted(file);
                TransferFailure? failure = null;
                try
                {
                    await DownloadFileAsync(file, token, observer, ct).ConfigureAwait(false);
                }
                catch (LocalNameTakenException ex)
                {
                    failure = new TransferFailure(TransferFailureKind.LocalNameTaken, ex.Message);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    failure = new TransferFailure(TransferFailureKind.Failed, ex.Message);
                }

                results[index] = new DownloadFileResult(file, failure);
                observer.FileFinished(token, file, failure);
            }).ConfigureAwait(false);

        return new DownloadResult(results);
    }

    private static DownloadPlan PlanSingleFile(FileNode file, RemotePath remotePath, string localFolder)
    {
        if (ContentlessMediaTypes.Contains(file.MediaType))
        {
            throw new DownloadTargetException(DownloadRefusal.NoFileContent, remotePath.ToString(), $"{remotePath} is a Proton Docs/Sheets document, which has no file content to download.");
        }

        if (!file.Name.TryGetValue(out var remoteName))
        {
            throw new DownloadTargetException(DownloadRefusal.NameNotDecryptable, remotePath.ToString(), $"{remotePath}: the file name could not be decrypted.");
        }

        var destination = Path.Combine(localFolder, LocalNames.ToLocalName(remoteName));
        LocalNames.EnsureInside(localFolder, destination);

        if (Path.Exists(destination) || new FileInfo(destination).LinkTarget is not null)
        {
            throw new DownloadTargetException(DownloadRefusal.LocalNameTaken, destination, $"{destination} already exists.");
        }

        var plan = new DownloadPlan { LocalFolder = localFolder, LocalFolderTarget = FolderTarget(localFolder) };
        plan.Files.Add(new FileToDownload(file, remotePath.ToString(), destination));
        return plan;
    }

    private async Task<DownloadPlan> PlanFolderAsync(FolderNode root, RemotePath remotePath, string localFolder, CancellationToken cancellationToken)
    {
        var plan = new DownloadPlan { LocalFolder = localFolder, LocalFolderTarget = FolderTarget(localFolder) };

        // Level by level, with the details of each level fetched in large batches (see RemoteTreeWalker).
        using var activity = Activity.Begin($"Listing {remotePath} on Proton Drive", "items");
        var nameComparer = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

        await drive.WalkAsync(
            root,
            new LocalTarget(remotePath.IsRoot ? string.Empty : remotePath.ToString(), localFolder, new HashSet<string>(nameComparer)),
            (child, parent) =>
            {
                activity.Increment();
                if (!child.Name.TryGetValue(out var remoteName))
                {
                    plan.Skipped.Add($"{parent.RemoteDisplayPath}/{DriveBrowser.GetName(child)}");
                    return null;
                }

                var childRemotePath = $"{parent.RemoteDisplayPath}/{remoteName}";

                switch (child)
                {
                    case FolderNode:
                    {
                        var childLocalPath = LocalPathFor(remoteName, parent, localFolder);
                        plan.FoldersToCreate.Add(childLocalPath);
                        activity.SetDetail(childRemotePath);
                        return new LocalTarget(childRemotePath, childLocalPath, new HashSet<string>(nameComparer));
                    }

                    case FileNode file when ContentlessMediaTypes.Contains(file.MediaType):
                        plan.Skipped.Add($"{childRemotePath} (Proton Docs/Sheets document, no file content)");
                        return null;

                    case FileNode file:
                        plan.Files.Add(new FileToDownload(file, childRemotePath, LocalPathFor(remoteName, parent, localFolder)));
                        return null;

                    default:
                        plan.Skipped.Add($"{childRemotePath} (unsupported item type)");
                        return null;
                }
            },
            cancellationToken).ConfigureAwait(false);

        // Items arrive in no particular order within a level; list and download in path order. Parents keep coming
        // before their children: a parent's path is a prefix of its children's.
        plan.Files.Sort((a, b) => string.CompareOrdinal(a.RemotePath, b.RemotePath));
        plan.FoldersToCreate.Sort(StringComparer.Ordinal);
        plan.Skipped.Sort(StringComparer.Ordinal);
        return plan;
    }

    /// <summary>
    /// Where <paramref name="folder"/> leads, symbolic links (and Windows junctions) in its last part followed to the
    /// end; null if nothing is there.
    /// </summary>
    private static string? FolderTarget(string folder)
    {
        var info = new DirectoryInfo(folder);
        if (info.LinkTarget is not null)
        {
            try
            {
                return Directory.ResolveLinkTarget(folder, returnFinalTarget: true)?.FullName ?? info.LinkTarget;
            }
            catch (IOException)
            {
                // A loop of links: compare what the link itself says.
                return info.LinkTarget;
            }
        }

        return info.Exists ? info.FullName : null;
    }

    /// <summary>A local path for a remote name inside the parent's local folder: safe, inside the download folder, and unique.</summary>
    private static string LocalPathFor(string remoteName, LocalTarget parent, string localFolder)
    {
        var localName = MakeUnique(LocalNames.ToLocalName(remoteName), parent.UsedLocalNames);
        var path = Path.Combine(parent.LocalPath, localName);
        LocalNames.EnsureInside(localFolder, path);
        return path;
    }

    internal static string MakeUnique(string name, HashSet<string> used)
    {
        if (used.Add(name))
        {
            return name;
        }

        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var i = 2; ; i++)
        {
            var candidate = $"{stem} ({i}){extension}";
            if (used.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private async Task DownloadFileAsync(FileToDownload item, object? token, IDownloadObserver observer, CancellationToken cancellationToken)
    {
        var partialPath = item.LocalPath + PartialSuffix;

        try
        {
            var output = PartialFile.Create(partialPath);
            await using (output.ConfigureAwait(false))
            {
                await drive.DownloadFileAsync(
                    new DownloadFileRequest(
                        item.Node,
                        output,
                        written => observer.Progress(token, written),
                        (delay, ex) => observer.Retrying(item, delay, ex.Message)),
                    cancellationToken).ConfigureAwait(false);
            }

            // Never over an existing file: one that appeared since the plan makes this file fail instead.
            try
            {
                File.Move(partialPath, item.LocalPath, overwrite: false);
            }
            catch (IOException ex) when (Path.Exists(item.LocalPath) || new FileInfo(item.LocalPath).LinkTarget is not null)
            {
                throw new LocalNameTakenException(ex.Message, ex);
            }

            var revision = item.Node.ActiveRevision;
            var modified = revision.ClaimedModificationTime?.UtcDateTime ?? DateTime.SpecifyKind(revision.CreationTime, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(item.LocalPath, modified);
        }
        catch
        {
            TryDelete(partialPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort.
        }
    }

    /// <summary>A remote folder being listed, the local folder its contents go into, and the local names used there.</summary>
    private sealed record LocalTarget(string RemoteDisplayPath, string LocalPath, HashSet<string> UsedLocalNames);

    /// <summary>A file with the name appeared locally during the download; it was left as it is.</summary>
    private sealed class LocalNameTakenException(string message, Exception inner) : IOException(message, inner);
}
