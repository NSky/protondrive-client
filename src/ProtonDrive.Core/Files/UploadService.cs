using NSkyLabs.ProtonDrive.Core.Diagnostics;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.IO;
using Proton.Drive.Sdk;
using Proton.Drive.Sdk.Nodes;
using Proton.Sdk;

namespace NSkyLabs.ProtonDrive.Core.Files;

/// <summary>An upload was refused before anything was sent: <see cref="Refusal"/> says why, <see cref="Path"/> what.</summary>
public sealed class UploadTargetException(UploadRefusal refusal, string path, string message) : Exception(message)
{
    public UploadRefusal Refusal { get; } = refusal;

    public string Path { get; } = path;
}

/// <summary>The parts of Proton Drive an upload needs: <see cref="SdkDrive"/> in the app, an in-memory tree in tests.</summary>
internal interface IUploadDrive
{
    /// <summary>Like <see cref="DriveBrowser.ResolveAsync"/>: the node, and the folders walked through (root to parent).</summary>
    Task<Node> ResolveAsync(RemotePath path, List<Node> ancestors, CancellationToken cancellationToken);

    /// <summary>A folder's children, without items in the trash (they do not hold their names).</summary>
    IAsyncEnumerable<Node> ListChildrenAsync(FolderNode folder, CancellationToken cancellationToken);

    /// <summary>Creates a folder; throws <see cref="NodeWithSameNameExistsException"/> if the name is taken.</summary>
    Task<NodeUid> CreateFolderAsync(NodeUid parentUid, string name, DateTimeOffset? lastModificationTime, CancellationToken cancellationToken);

    /// <summary>
    /// Uploads a new file, retrying where the transfer can be resumed; throws <see cref="NodeWithSameNameExistsException"/>
    /// if the name is taken. It never replaces an existing file.
    /// </summary>
    Task UploadFileAsync(UploadFileRequest request, CancellationToken cancellationToken);
}

/// <param name="OnProgress">Called with the bytes sent so far.</param>
/// <param name="OnRetry">Called before a retry: the delay, and the error that paused the transfer.</param>
internal sealed record UploadFileRequest(
    NodeUid ParentUid,
    string Name,
    string MediaType,
    FileInfo File,
    DateTime LastModificationTime,
    Action<long> OnProgress,
    Action<TimeSpan, Exception> OnRetry);

/// <summary>What the upload reports while it runs; the command shows it (progress display, log lines).</summary>
internal interface IUploadObserver
{
    void FoldersCreated(int count);

    /// <summary>A file starts; the returned object comes back in the other calls for that file.</summary>
    object? FileStarted(FileToUpload file);

    void Progress(object? token, long uploadedBytes);

    void Retrying(FileToUpload file, TimeSpan delay, string reason);

    void FileFinished(object? token, FileToUpload file, TransferFailure? failure);
}

/// <summary>A checked local path and the existing remote folder it goes into.</summary>
internal sealed record UploadRequest(string LocalPath, RemotePath TargetPath, FolderNode TargetFolder);

/// <summary>A remote folder that files and folders go into: either an existing one or one to be created.</summary>
internal sealed class UploadFolder(string displayPath, NodeUid? uid, FolderNode? existing)
{
    public string DisplayPath { get; } = displayPath;

    /// <summary>Known for existing folders; set once a new folder is created.</summary>
    public NodeUid? Uid { get; set; } = uid;

    public FolderNode? Existing { get; } = existing;

    public UploadFolder? Parent { get; init; }

    public string? Name { get; init; }

    public DateTimeOffset? LastModificationTime { get; init; }

    /// <summary>How deep the folder is, for creating parents before children.</summary>
    public int Depth => DisplayPath.Count(c => c == '/');
}

internal sealed record FileToUpload(FileInfo File, string Name, UploadFolder Parent, string RemoteDisplayPath);

/// <summary>
/// What an upload would do, checked against Proton Drive before the first byte is sent. With any
/// <see cref="Conflicts"/>, nothing may be uploaded.
/// </summary>
internal sealed class UploadPlan
{
    public required UploadRequest Request { get; init; }

    public List<UploadFolder> FoldersToCreate { get; } = [];

    public List<FileToUpload> Files { get; } = [];

    /// <summary>Remote items that already have a name being uploaded, such as <c>/Docs/a.txt (file)</c>.</summary>
    public List<string> Conflicts { get; } = [];

    /// <summary>Local items that are not uploaded, with the reason, such as <c>/home/me/link (symbolic link)</c>.</summary>
    public List<string> Skipped { get; } = [];

    public long TotalBytes { get; set; }

    public bool CanUpload => Conflicts.Count == 0;
}

/// <summary>One file of an upload: <see cref="Failure"/> is null when it was uploaded.</summary>
internal sealed record UploadFileResult(FileToUpload File, TransferFailure? Failure)
{
    public string? Error => Failure?.Message;
}

internal sealed record UploadResult(int FoldersCreated, IReadOnlyList<UploadFileResult> Files, string? StoppedBecause)
{
    public int Failed => Files.Count(f => f.Error is not null);

    public int Succeeded => Files.Count - Failed;
}

/// <summary>
/// Uploads a local file, or a local folder with everything in it, into an existing remote folder, without printing
/// anything: the CLI's <c>UploadCommand</c> and the MCP server show the results.
/// </summary>
/// <remarks>
/// <para>Nothing on the server is ever overwritten. <see cref="PlanAsync"/> checks every name against the server
/// before the first byte is sent, and the upload is refused if anything would collide. Existing remote folders with
/// the same name as a local folder are reused, so new files can be added to them; a remote file where a local folder
/// would go (or the other way round) is a conflict.</para>
/// <para>If a name appears on the server after the check, the SDK refuses to create it: a folder stops the upload
/// before any file is sent, and a file fails on its own. Symbolic links are skipped, never followed. Named pipes,
/// sockets and devices are skipped too (see <see cref="LocalFileType"/>), and each file is checked again just
/// before it is read.</para>
/// </remarks>
internal sealed class UploadService(IUploadDrive drive)
{
    internal const int MaxParallelFiles = 4;

    /// <summary>Checks the local path and resolves the remote folder. Throws <see cref="UploadTargetException"/> if either is wrong.</summary>
    public async Task<UploadRequest> PrepareAsync(string localPathArgument, RemotePath targetPath, CancellationToken cancellationToken)
    {
        var localPath = ValidateLocalPath(localPathArgument);
        var target = await drive.ResolveAsync(targetPath, [], cancellationToken).ConfigureAwait(false) as FolderNode
            ?? throw new UploadTargetException(UploadRefusal.TargetNotAFolder, targetPath.ToString(), $"{targetPath} is not a folder.");

        return new UploadRequest(localPath, targetPath, target);
    }

    internal static string ValidateLocalPath(string argument)
    {
        if (string.IsNullOrWhiteSpace(argument))
        {
            throw new UploadTargetException(UploadRefusal.LocalPathEmpty, argument, "The local path must not be empty.");
        }

        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(argument));

        if (Directory.Exists(fullPath))
        {
            if (Path.GetPathRoot(fullPath) == fullPath)
            {
                throw new UploadTargetException(UploadRefusal.FileSystemRoot, fullPath, $"Refusing to upload the file system root ({fullPath}).");
            }

            return fullPath;
        }

        var kind = LocalFileType.Get(fullPath);
        return kind switch
        {
            LocalFileKind.Regular => fullPath,
            LocalFileKind.Missing => throw new UploadTargetException(UploadRefusal.LocalPathMissing, fullPath, $"{fullPath} does not exist."),
            _ => throw new UploadTargetException(UploadRefusal.NotARegularFileOrFolder, fullPath, $"{fullPath} is {LocalFileType.Describe(kind)}, not a regular file or folder."),
        };
    }

    /// <summary>
    /// Walks the local tree and compares it with the server, changing nothing. Remote folders are only listed where
    /// the local tree meets an existing remote folder; below a folder that will be created everything is new.
    /// </summary>
    public async Task<UploadPlan> PlanAsync(UploadRequest request, CancellationToken cancellationToken)
    {
        var plan = new UploadPlan { Request = request };
        var targetDisplayPath = request.TargetPath.IsRoot ? string.Empty : request.TargetPath.ToString();
        var root = new UploadFolder(targetDisplayPath, request.TargetFolder.Uid, request.TargetFolder);

        // Pending local folders, with the remote folder their contents go into.
        using var activity = Activity.Begin("Comparing local items with Proton Drive", "items");
        var pending = new Queue<(IReadOnlyList<FileSystemInfo> Entries, UploadFolder Parent)>();
        pending.Enqueue(([File.Exists(request.LocalPath) ? new FileInfo(request.LocalPath) : new DirectoryInfo(request.LocalPath)], root));

        while (pending.TryDequeue(out var current))
        {
            activity.SetDetail(current.Parent.DisplayPath);
            var remoteChildren = current.Parent.Existing is { } existingFolder
                ? await ListByNameAsync(existingFolder, cancellationToken).ConfigureAwait(false)
                : null;

            foreach (var entry in current.Entries)
            {
                activity.Increment();
                var name = entry.Name;
                var remoteDisplayPath = $"{current.Parent.DisplayPath}/{name}";

                if (entry.LinkTarget is not null)
                {
                    plan.Skipped.Add($"{entry.FullName} (symbolic link)");
                    continue;
                }

                Node? existing = null;
                remoteChildren?.TryGetValue(name, out existing);

                switch (entry)
                {
                    case FileInfo file when LocalFileType.Get(file.FullName) is var kind && kind != LocalFileKind.Regular:
                        // .NET shows FIFOs, sockets and devices as files; reading one could block forever.
                        plan.Skipped.Add($"{entry.FullName} ({LocalFileType.Describe(kind)}, not a regular file)");
                        break;

                    case FileInfo file:
                        if (existing is not null)
                        {
                            plan.Conflicts.Add(DescribeConflict(remoteDisplayPath, existing));
                            continue;
                        }

                        plan.Files.Add(new FileToUpload(file, name, current.Parent, remoteDisplayPath));
                        plan.TotalBytes += file.Length;
                        break;

                    case DirectoryInfo directory:
                        UploadFolder folder;
                        if (existing is null)
                        {
                            folder = new UploadFolder(remoteDisplayPath, uid: null, existing: null)
                            {
                                Parent = current.Parent,
                                Name = name,
                                LastModificationTime = directory.LastWriteTimeUtc,
                            };
                            plan.FoldersToCreate.Add(folder);
                        }
                        else if (existing is FolderNode existingChild)
                        {
                            // Merge into the existing folder: only its files are checked for collisions.
                            folder = new UploadFolder(remoteDisplayPath, existingChild.Uid, existingChild);
                        }
                        else
                        {
                            plan.Conflicts.Add(DescribeConflict(remoteDisplayPath, existing));
                            continue;
                        }

                        IReadOnlyList<FileSystemInfo> children;
                        try
                        {
                            children = directory.EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
                        }
                        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                        {
                            throw new UploadTargetException(UploadRefusal.LocalFolderUnreadable, directory.FullName, $"Cannot read {directory.FullName}: {ex.Message}");
                        }

                        pending.Enqueue((children, folder));
                        break;

                    default:
                        plan.Skipped.Add($"{entry.FullName} (not a regular file or folder)");
                        break;
                }
            }
        }

        return plan;
    }

    /// <summary>
    /// Creates the folders of a plan without conflicts, then uploads its files, several at once. A folder that appeared
    /// on the server after the check stops the upload before any file is sent.
    /// </summary>
    public async Task<UploadResult> ExecuteAsync(UploadPlan plan, IUploadObserver observer, CancellationToken cancellationToken)
    {
        if (!plan.CanUpload)
        {
            throw new InvalidOperationException("An upload plan with conflicts cannot be carried out.");
        }

        var stopped = await CreateFoldersAsync(plan, cancellationToken).ConfigureAwait(false);
        if (stopped is not null)
        {
            return new UploadResult(0, [], stopped);
        }

        if (plan.FoldersToCreate.Count > 0)
        {
            observer.FoldersCreated(plan.FoldersToCreate.Count);
        }

        var results = new UploadFileResult[plan.Files.Count];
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
                    await UploadFileAsync(file, token, observer, ct).ConfigureAwait(false);
                }
                catch (NodeWithSameNameExistsException)
                {
                    failure = new TransferFailure(TransferFailureKind.RemoteNameTaken, "it appeared on Proton Drive after the check; not overwritten");
                }
                catch (LocalFileChangedException ex)
                {
                    failure = new TransferFailure(ex.Kind, ex.Message);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    failure = new TransferFailure(TransferFailureKind.Failed, ex.Message);
                }

                results[index] = new UploadFileResult(file, failure);
                observer.FileFinished(token, file, failure);
            }).ConfigureAwait(false);

        return new UploadResult(plan.FoldersToCreate.Count, results, null);
    }

    private async Task UploadFileAsync(FileToUpload item, object? token, IUploadObserver observer, CancellationToken cancellationToken)
    {
        var parentUid = item.Parent.Uid ?? throw new InvalidOperationException($"Parent of {item.RemoteDisplayPath} was not created.");

        // Checked again just before reading: the file could have been replaced by a FIFO or device since the plan.
        var kind = LocalFileType.Get(item.File.FullName);
        if (kind != LocalFileKind.Regular)
        {
            throw kind == LocalFileKind.Missing
                ? new LocalFileChangedException(TransferFailureKind.LocalFileMissing, "it no longer exists locally")
                : new LocalFileChangedException(TransferFailureKind.NotARegularFile, $"it is now {LocalFileType.Describe(kind)}, not a regular file; not uploaded");
        }

        item.File.Refresh();
        await drive.UploadFileAsync(
            new UploadFileRequest(
                parentUid,
                item.Name,
                MediaTypes.FromFileName(item.Name),
                item.File,
                item.File.LastWriteTimeUtc,
                uploaded => observer.Progress(token, uploaded),
                (delay, ex) => observer.Retrying(item, delay, ex.Message)),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Creates the new folders, parents first; returns why it stopped, or null when all were created.</summary>
    private async Task<string?> CreateFoldersAsync(UploadPlan plan, CancellationToken cancellationToken)
    {
        // One level at a time, so each parent's UID is known when its children are created; the folders of one level
        // are created several at once, since each creation is bound by round trips to the server.
        using var activity = Activity.Begin("Creating folders on Proton Drive", "folders");
        activity.SetTotal(plan.FoldersToCreate.Count);

        foreach (var level in plan.FoldersToCreate.GroupBy(f => f.Depth).OrderBy(g => g.Key))
        {
            string? stopped = null;
            await Parallel.ForEachAsync(
                level,
                new ParallelOptions { MaxDegreeOfParallelism = RemoteTreeWalker.ListingParallelism, CancellationToken = cancellationToken },
                async (folder, ct) =>
                {
                    activity.SetDetail(folder.DisplayPath);
                    var parentUid = folder.Parent!.Uid ?? throw new InvalidOperationException($"Parent of {folder.DisplayPath} was not created.");
                    try
                    {
                        folder.Uid = await drive.CreateFolderAsync(parentUid, folder.Name!, folder.LastModificationTime, ct).ConfigureAwait(false);
                        activity.Increment();
                    }
                    catch (NodeWithSameNameExistsException)
                    {
                        Interlocked.CompareExchange(
                            ref stopped,
                            $"{folder.DisplayPath} appeared on Proton Drive after the check. Stopped; nothing was overwritten.",
                            null);
                    }
                }).ConfigureAwait(false);

            if (stopped is not null)
            {
                return stopped;
            }
        }

        return null;
    }

    /// <summary>A remote folder's children by exact name. Items in the trash are left out: they do not hold their names.</summary>
    private async Task<Dictionary<string, Node>> ListByNameAsync(FolderNode folder, CancellationToken cancellationToken)
    {
        var byName = new Dictionary<string, Node>(StringComparer.Ordinal);

        await foreach (var child in drive.ListChildrenAsync(folder, cancellationToken).ConfigureAwait(false))
        {
            if (child.Name.TryGetValue(out var name))
            {
                byName[name] = child;
            }
        }

        return byName;
    }

    private static string DescribeConflict(string remoteDisplayPath, Node existing)
    {
        var kind = existing is FolderNode ? "folder" : "file";
        return $"{remoteDisplayPath} ({kind})";
    }

    /// <summary>The local file changed since the plan in a way that stops it being read.</summary>
    private sealed class LocalFileChangedException(TransferFailureKind kind, string message) : IOException(message)
    {
        public TransferFailureKind Kind { get; } = kind;
    }
}
