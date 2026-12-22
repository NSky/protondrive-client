using System.Runtime.CompilerServices;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;
using Proton.Drive.Sdk;
using Proton.Drive.Sdk.Nodes;
using Proton.Drive.Sdk.Nodes.Move;
using Proton.Sdk;

namespace NSkyLabs.ProtonDrive.Tests;

/// <summary>
/// "My files" in memory, for the file services. Paths resolve like <see cref="DriveBrowser"/> (the folders walked
/// through become the ancestors, trashed items are invisible), and moves, trashing and deletions change the tree.
/// Results come back in reverse order, so callers must match them by node, not by position.
/// </summary>
internal sealed class FakeDrive : IDriveBackend
{
    private readonly Dictionary<NodeUid, Node> _nodes = [];
    private readonly Dictionary<NodeUid, byte[]> _contents = [];
    private int _next;

    public FakeDrive()
    {
        _next = -1;
        RootUid = NewUid();
        _nodes[RootUid] = new FolderNode { Uid = RootUid, ParentUid = null, Name = "root", CreationTime = DateTime.UtcNow, NameAuthor = default(Author), KeyAuthor = default(Author), OwnedBy = new OwnedBy(), IsShared = false, IsSharedByUrl = false, DirectRole = MemberRole.Inherited, Errors = [] };
    }

    public NodeUid RootUid { get; }

    public List<(List<NodeMoveItem> Items, NodeUid Target)> Calls { get; } = [];

    public List<List<NodeUid>> TrashCalls { get; } = [];

    public List<List<NodeUid>> DeleteCalls { get; } = [];

    /// <summary>Moves of these nodes fail.</summary>
    public HashSet<NodeUid> FailUids { get; } = [];

    /// <summary>When set, every path lookup throws it, as the SDK does when Proton refuses a request.</summary>
    public Exception? LookupFailure { get; set; }

    /// <summary>Moves of these nodes get no result.</summary>
    public HashSet<NodeUid> SkipResultUids { get; } = [];

    public HashSet<NodeUid> FailTrashUids { get; } = [];

    public HashSet<NodeUid> SkipTrashResultUids { get; } = [];

    public HashSet<NodeUid> FailDeleteUids { get; } = [];

    /// <summary>Folders created, in order: (parent, name, modification time).</summary>
    public List<(NodeUid Parent, string Name, DateTimeOffset? Modified)> CreatedFolders { get; } = [];

    /// <summary>Files uploaded: the request, by remote name.</summary>
    public List<UploadFileRequest> Uploads { get; } = [];

    /// <summary>Called with the parent and name just before a folder is created or a file uploaded, to change the tree meanwhile.</summary>
    public Action<NodeUid, string>? BeforeCreate { get; set; }

    /// <summary>Uploads of files with these names fail.</summary>
    public HashSet<string> FailUploadNames { get; } = [];

    /// <summary>Uploads of files with these names are paused once and retried.</summary>
    public HashSet<string> RetryUploadNames { get; } = [];

    /// <summary>How long each upload takes, to see how many run at once.</summary>
    public TimeSpan UploadDelay { get; set; }

    public int MaxConcurrentUploads { get; private set; }

    private int _concurrentUploads;

    /// <summary>Downloads of files with these names write half their content, then fail.</summary>
    public HashSet<string> FailDownloadNames { get; } = [];

    /// <summary>Downloads of files with these names are paused once and retried.</summary>
    public HashSet<string> RetryDownloadNames { get; } = [];

    /// <summary>Called with the file just before its content is written, to change the local disk meanwhile.</summary>
    public Action<FileNode>? BeforeDownload { get; set; }

    public TimeSpan DownloadDelay { get; set; }

    public int MaxConcurrentDownloads { get; private set; }

    private int _concurrentDownloads;

    /// <summary>This node is found by name, but the copy returned from a lookup has an undecryptable name.</summary>
    public NodeUid? UndecryptableOnResolve { get; set; }

    public Node Folder(string path) => Add(path, isFolder: true, trashed: false, decryptable: true);

    public Node File(string path, bool trashed = false, bool decryptable = true) => Add(path, isFolder: false, trashed, decryptable);

    /// <summary>A file with content, a media type and a claimed modification time, for downloads.</summary>
    public FileNode File(string path, string content, string mediaType = "text/plain", DateTimeOffset? modified = null)
    {
        var file = (FileNode)Add(path, isFolder: false, trashed: false, decryptable: true);
        var bytes = System.Text.Encoding.UTF8.GetBytes(content);
        file = file with
        {
            MediaType = mediaType,
            ActiveRevision = file.ActiveRevision with { ClaimedSize = bytes.Length, StorageSize = bytes.Length + 100, ClaimedModificationTime = modified },
        };
        _nodes[file.Uid] = file;
        _contents[file.Uid] = bytes;
        return file;
    }

    /// <summary>Changes a node in place (for example to make its name undecryptable).</summary>
    public void Replace(Node node) => _nodes[node.Uid] = node;

    public NodeUid Uid(string path) => Find(RemotePath.Parse(path)) ?? throw new InvalidOperationException($"{path} is not in the fake drive.");

    /// <summary>Whether the path exists outside the trash.</summary>
    public bool Exists(string path) => Find(RemotePath.Parse(path)) is not null;

    public bool IsTrashed(NodeUid uid) => _nodes.TryGetValue(uid, out var node) && node.TrashTime is not null;

    public bool IsGone(NodeUid uid) => !_nodes.ContainsKey(uid);

    public Task<Node> ResolveAsync(RemotePath path, List<Node> ancestors, CancellationToken cancellationToken)
    {
        if (LookupFailure is { } failure)
        {
            throw failure;
        }

        var current = _nodes[RootUid];
        foreach (var segment in path.Segments)
        {
            ancestors.Add(current);
            if (current is not FolderNode)
            {
                throw new RemotePathNotFoundException(path, $"'{current.Name.GetValueOrDefault()}' is not a folder");
            }

            current = Children(current.Uid).FirstOrDefault(c => c.Name.TryGetValue(out var name) && name == segment)
                ?? throw new RemotePathNotFoundException(path, $"'{segment}' not found");
        }

        if (current.Uid == UndecryptableOnResolve)
        {
            current = current with { Name = new InvalidDataException("bad key") };
        }

        return Task.FromResult(current);
    }

    public async IAsyncEnumerable<Node> ListChildrenAsync(FolderNode folder, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var child in Children(folder.Uid))
        {
            await Task.Yield();
            yield return child;
        }
    }

    /// <summary>How many times a folder's children were listed by UID (for <c>mkdir</c>).</summary>
    public int ListByUidCalls { get; private set; }

    public async IAsyncEnumerable<Node> ListChildrenAsync(NodeUid folderUid, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ListByUidCalls++;
        foreach (var child in Children(folderUid).ToList())
        {
            await Task.Yield();
            yield return child;
        }
    }

    public async IAsyncEnumerable<IdentifiedResult<NodeUid, Exception>> MoveNodesAsync(
        IEnumerable<NodeMoveItem> items,
        NodeUid targetFolderUid,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var list = items.ToList();
        Calls.Add((list, targetFolderUid));

        foreach (var item in Enumerable.Reverse(list))
        {
            await Task.Yield();
            if (SkipResultUids.Contains(item.NodeUid))
            {
                continue;
            }

            if (FailUids.Contains(item.NodeUid))
            {
                yield return IdentifiedResult<NodeUid, Exception>.Failure(item.NodeUid, new Exception("server said no"));
                continue;
            }

            _nodes[item.NodeUid] = _nodes[item.NodeUid] with { ParentUid = targetFolderUid, Name = item.TargetName };
            yield return IdentifiedResult<NodeUid, Exception>.Success(item.NodeUid);
        }
    }

    public async IAsyncEnumerable<IdentifiedResult<NodeUid, Exception>> TrashNodesAsync(IReadOnlyList<NodeUid> uids, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        TrashCalls.Add([.. uids]);

        foreach (var uid in uids.Reverse())
        {
            await Task.Yield();
            if (SkipTrashResultUids.Contains(uid))
            {
                continue;
            }

            if (FailTrashUids.Contains(uid))
            {
                yield return IdentifiedResult<NodeUid, Exception>.Failure(uid, new Exception("trash refused"));
                continue;
            }

            _nodes[uid] = _nodes[uid] with { TrashTime = DateTime.UtcNow };
            yield return IdentifiedResult<NodeUid, Exception>.Success(uid);
        }
    }

    public async IAsyncEnumerable<IdentifiedResult<NodeUid, Exception>> DeleteNodesAsync(IReadOnlyList<NodeUid> uids, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        DeleteCalls.Add([.. uids]);

        foreach (var uid in uids.Reverse())
        {
            await Task.Yield();
            if (FailDeleteUids.Contains(uid))
            {
                yield return IdentifiedResult<NodeUid, Exception>.Failure(uid, new Exception("delete refused"));
                continue;
            }

            // Like Proton Drive: only items in the trash can be deleted for good.
            if (!IsTrashed(uid))
            {
                yield return IdentifiedResult<NodeUid, Exception>.Failure(uid, new Exception("not in the trash"));
                continue;
            }

            RemoveWithChildren(uid);
            yield return IdentifiedResult<NodeUid, Exception>.Success(uid);
        }
    }

    public Task<NodeUid> CreateFolderAsync(NodeUid parentUid, string name, DateTimeOffset? lastModificationTime, CancellationToken cancellationToken)
    {
        lock (_nodes)
        {
            BeforeCreate?.Invoke(parentUid, name);
            ThrowIfTaken(parentUid, name);
            CreatedFolders.Add((parentUid, name, lastModificationTime));
            return Task.FromResult(AddNode(parentUid, name, isFolder: true).Uid);
        }
    }

    public async Task UploadFileAsync(UploadFileRequest request, CancellationToken cancellationToken)
    {
        var running = Interlocked.Increment(ref _concurrentUploads);
        lock (_nodes)
        {
            MaxConcurrentUploads = Math.Max(MaxConcurrentUploads, running);
        }

        try
        {
            if (UploadDelay > TimeSpan.Zero)
            {
                await Task.Delay(UploadDelay, cancellationToken);
            }

            if (RetryUploadNames.Contains(request.Name))
            {
                request.OnRetry(TimeSpan.FromSeconds(2), new IOException("connection reset"));
            }

            if (FailUploadNames.Contains(request.Name))
            {
                throw new IOException("upload broke");
            }

            lock (_nodes)
            {
                BeforeCreate?.Invoke(request.ParentUid, request.Name);
                ThrowIfTaken(request.ParentUid, request.Name);
                request.OnProgress(request.File.Length);
                Uploads.Add(request);
                AddNode(request.ParentUid, request.Name, isFolder: false);
            }
        }
        finally
        {
            Interlocked.Decrement(ref _concurrentUploads);
        }
    }

    public async Task WalkAsync<TContext>(FolderNode root, TContext rootContext, Func<Node, TContext, TContext?> visit, CancellationToken cancellationToken)
        where TContext : class
    {
        var level = new List<(NodeUid Folder, TContext Context)> { (root.Uid, rootContext) };
        while (level.Count > 0)
        {
            var next = new List<(NodeUid, TContext)>();

            // Reverse order within a level: callers must not rely on it (the SDK gives no order either).
            foreach (var (folder, context) in level)
            {
                foreach (var child in Children(folder).Reverse().ToList())
                {
                    await Task.Yield();
                    if (visit(child, context) is { } childContext && child is FolderNode)
                    {
                        next.Add((child.Uid, childContext));
                    }
                }
            }

            level = next;
        }
    }

    public async Task DownloadFileAsync(DownloadFileRequest request, CancellationToken cancellationToken)
    {
        var running = Interlocked.Increment(ref _concurrentDownloads);
        lock (_contents)
        {
            MaxConcurrentDownloads = Math.Max(MaxConcurrentDownloads, running);
        }

        try
        {
            if (DownloadDelay > TimeSpan.Zero)
            {
                await Task.Delay(DownloadDelay, cancellationToken);
            }

            var name = request.File.Name.GetValueOrDefault() ?? string.Empty;
            BeforeDownload?.Invoke(request.File);
            var content = _contents.TryGetValue(request.File.Uid, out var bytes) ? bytes : System.Text.Encoding.UTF8.GetBytes($"content of {name}");

            if (RetryDownloadNames.Contains(name))
            {
                request.OnRetry(TimeSpan.FromSeconds(2), new IOException("connection reset"));
            }

            if (FailDownloadNames.Contains(name))
            {
                await request.Output.WriteAsync(content.AsMemory(0, content.Length / 2), cancellationToken);
                throw new IOException("network broke");
            }

            await request.Output.WriteAsync(content, cancellationToken);
            request.OnProgress(content.Length);
        }
        finally
        {
            Interlocked.Decrement(ref _concurrentDownloads);
        }
    }

    /// <summary>Like Proton Drive: a name taken by an item outside the trash cannot be created again.</summary>
    private void ThrowIfTaken(NodeUid parentUid, string name)
    {
        if (Children(parentUid).Any(c => c.Name.TryGetValue(out var existing) && existing == name))
        {
            throw new NodeWithSameNameExistsException();
        }
    }

    /// <summary>Adds an item directly under a folder, as if created on another device.</summary>
    public Node AddNode(NodeUid parentUid, string name, bool isFolder) => Create(parentUid, name, isFolder, trashed: false, decryptable: true);

    private void RemoveWithChildren(NodeUid uid)
    {
        foreach (var child in _nodes.Values.Where(n => n.ParentUid == uid).Select(n => n.Uid).ToList())
        {
            RemoveWithChildren(child);
        }

        _nodes.Remove(uid);
    }

    private IEnumerable<Node> Children(NodeUid parent) => _nodes.Values.Where(n => n.ParentUid == parent && n.TrashTime is null);

    private NodeUid? Find(RemotePath path)
    {
        var current = RootUid;
        foreach (var segment in path.Segments)
        {
            var child = Children(current).FirstOrDefault(c => c.Name.TryGetValue(out var name) && name == segment);
            if (child is null)
            {
                return null;
            }

            current = child.Uid;
        }

        return current;
    }

    private Node Add(string path, bool isFolder, bool trashed, bool decryptable)
    {
        var remote = RemotePath.Parse(path);
        var parent = Find(MoveService.Parent(remote)) ?? throw new InvalidOperationException($"No parent for {path}.");
        return Create(parent, remote.Segments[^1], isFolder, trashed, decryptable);
    }

    private Node Create(NodeUid parent, string plainName, bool isFolder, bool trashed, bool decryptable)
    {
        var uid = NewUid();
        Result<string, Exception> name = decryptable ? plainName : new InvalidDataException("bad key");
        DateTime? trashTime = trashed ? DateTime.UtcNow : null;

        Node node = isFolder
            ? new FolderNode { Uid = uid, ParentUid = parent, Name = name, CreationTime = DateTime.UtcNow, TrashTime = trashTime, NameAuthor = default(Author), KeyAuthor = default(Author), OwnedBy = new OwnedBy(), IsShared = false, IsSharedByUrl = false, DirectRole = MemberRole.Inherited, Errors = [] }
            : new FileNode
            {
                Uid = uid, ParentUid = parent, Name = name, CreationTime = DateTime.UtcNow, TrashTime = trashTime, NameAuthor = default(Author), KeyAuthor = default(Author), OwnedBy = new OwnedBy(), IsShared = false, IsSharedByUrl = false, DirectRole = MemberRole.Inherited, Errors = [],
                MediaType = "text/plain",
                TotalStorageSize = 1,
                ActiveRevision = new Revision { Uid = RevisionUid.Parse($"{uid}~rev"), State = RevisionState.Active, CreationTime = DateTime.UtcNow, StorageSize = 1, Thumbnails = [], ClaimedAdditionalMetadata = null },
            };

        _nodes[uid] = node;
        return node;
    }

    private NodeUid NewUid() => NodeUid.Parse($"vol~n{Interlocked.Increment(ref _next)}");
}
