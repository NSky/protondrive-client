using System.Runtime.CompilerServices;
using NSkyLabs.ProtonDrive.Cli.Drive;
using NSkyLabs.ProtonDrive.Core.Drive;
using Proton.Drive.Sdk;
using Proton.Drive.Sdk.Nodes;
using Proton.Drive.Sdk.Nodes.Move;
using Proton.Sdk;

namespace NSkyLabs.ProtonDrive.Sync.Tests;

/// <summary>
/// "My files" in memory, for the file services. Paths resolve like <see cref="DriveBrowser"/> (the folders walked
/// through become the ancestors, trashed items are invisible), and moves, trashing and deletions change the tree.
/// Results come back in reverse order, so callers must match them by node, not by position.
/// </summary>
internal sealed class FakeDrive : IMoveDrive, IDeleteDrive
{
    private readonly Dictionary<NodeUid, Node> _nodes = [];
    private int _next;

    public FakeDrive()
    {
        RootUid = NewUid();
        _nodes[RootUid] = new FolderNode { Uid = RootUid, ParentUid = null, Name = "root", CreationTime = DateTime.UtcNow, NameAuthor = default(Author), KeyAuthor = default(Author), OwnedBy = new OwnedBy(), IsShared = false, IsSharedByUrl = false, DirectRole = MemberRole.Inherited, Errors = [] };
    }

    public NodeUid RootUid { get; }

    public List<(List<NodeMoveItem> Items, NodeUid Target)> Calls { get; } = [];

    public List<List<NodeUid>> TrashCalls { get; } = [];

    public List<List<NodeUid>> DeleteCalls { get; } = [];

    /// <summary>Moves of these nodes fail.</summary>
    public HashSet<NodeUid> FailUids { get; } = [];

    /// <summary>Moves of these nodes get no result.</summary>
    public HashSet<NodeUid> SkipResultUids { get; } = [];

    public HashSet<NodeUid> FailTrashUids { get; } = [];

    public HashSet<NodeUid> SkipTrashResultUids { get; } = [];

    public HashSet<NodeUid> FailDeleteUids { get; } = [];

    /// <summary>This node is found by name, but the copy returned from a lookup has an undecryptable name.</summary>
    public NodeUid? UndecryptableOnResolve { get; set; }

    public Node Folder(string path) => Add(path, isFolder: true, trashed: false, decryptable: true);

    public Node File(string path, bool trashed = false, bool decryptable = true) => Add(path, isFolder: false, trashed, decryptable);

    public NodeUid Uid(string path) => Find(RemotePath.Parse(path)) ?? throw new InvalidOperationException($"{path} is not in the fake drive.");

    /// <summary>Whether the path exists outside the trash.</summary>
    public bool Exists(string path) => Find(RemotePath.Parse(path)) is not null;

    public bool IsTrashed(NodeUid uid) => _nodes.TryGetValue(uid, out var node) && node.TrashTime is not null;

    public bool IsGone(NodeUid uid) => !_nodes.ContainsKey(uid);

    public Task<Node> ResolveAsync(RemotePath path, List<Node> ancestors, CancellationToken cancellationToken)
    {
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
            current = current with { Name = new ProtonDriveError("bad key") };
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

    public async IAsyncEnumerable<NodeMoveResult> MoveNodesAsync(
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
                yield return new NodeMoveResult(item.NodeUid, new Exception("server said no"));
                continue;
            }

            _nodes[item.NodeUid] = _nodes[item.NodeUid] with { ParentUid = targetFolderUid, Name = item.TargetName };
            yield return new NodeMoveResult(item.NodeUid, Result<Exception>.Success);
        }
    }

    public async IAsyncEnumerable<NodeActionResult> TrashNodesAsync(IReadOnlyList<NodeUid> uids, [EnumeratorCancellation] CancellationToken cancellationToken)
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
                yield return new NodeActionResult(uid, new Exception("trash refused"));
                continue;
            }

            _nodes[uid] = _nodes[uid] with { TrashTime = DateTime.UtcNow };
            yield return new NodeActionResult(uid, Result<Exception>.Success);
        }
    }

    public async IAsyncEnumerable<NodeActionResult> DeleteNodesAsync(IReadOnlyList<NodeUid> uids, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        DeleteCalls.Add([.. uids]);

        foreach (var uid in uids.Reverse())
        {
            await Task.Yield();
            if (FailDeleteUids.Contains(uid))
            {
                yield return new NodeActionResult(uid, new Exception("delete refused"));
                continue;
            }

            // Like Proton Drive: only items in the trash can be deleted for good.
            if (!IsTrashed(uid))
            {
                yield return new NodeActionResult(uid, new Exception("not in the trash"));
                continue;
            }

            RemoveWithChildren(uid);
            yield return new NodeActionResult(uid, Result<Exception>.Success);
        }
    }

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
        var uid = NewUid();
        Result<string, ProtonDriveError> name = decryptable ? remote.Segments[^1] : new ProtonDriveError("bad key");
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

    private NodeUid NewUid() => NodeUid.Parse($"vol~n{_next++}");
}
