using System.Runtime.CompilerServices;
using NSkyLabs.ProtonDrive.Cli.Drive;
using NSkyLabs.ProtonDrive.Cli.Mcp;
using NSkyLabs.ProtonDrive.Core.Drive;
using Proton.Drive.Sdk;
using Proton.Drive.Sdk.Nodes;
using Proton.Drive.Sdk.Nodes.Move;
using Proton.Sdk;

namespace NSkyLabs.ProtonDrive.Sync.Tests;

public sealed class MoveServiceTests
{
    private readonly FakeMoveDrive _drive = new();

    public MoveServiceTests()
    {
        // /Docs/a.txt, /Docs/b.txt, /Docs/Sub/, /Archive/old.txt, /Archive/Docs (a file), /top.txt
        _drive.Folder("/Docs");
        _drive.File("/Docs/a.txt");
        _drive.File("/Docs/b.txt");
        _drive.Folder("/Docs/Sub");
        _drive.Folder("/Archive");
        _drive.File("/Archive/old.txt");
        _drive.File("/top.txt");
    }

    private MoveService Service => new(_drive);

    // ---- Moving and renaming ----

    [Fact]
    public async Task Several_items_move_into_an_existing_folder_and_keep_their_names()
    {
        var plan = await Plan(["/Docs/a.txt", "/Docs/b.txt"], "/Archive");
        var results = await Service.ExecuteAsync(plan, null, CancellationToken.None);

        Assert.All(results, r => Assert.True(r.Moved));
        Assert.True(_drive.Exists("/Archive/a.txt"));
        Assert.True(_drive.Exists("/Archive/b.txt"));
        Assert.False(_drive.Exists("/Docs/a.txt"));

        var call = Assert.Single(_drive.Calls);
        Assert.Equal(_drive.Uid("/Archive"), call.Target);
        Assert.All(call.Items, i => Assert.Equal(i.CurrentName, i.TargetName));
        Assert.All(call.Items, i => Assert.Equal(_drive.Uid("/Docs"), i.CurrentParentUid));
    }

    [Fact]
    public async Task One_item_moves_to_a_new_path_in_another_folder()
    {
        await Move(["/Docs/a.txt"], "/Archive/renamed.txt");

        Assert.True(_drive.Exists("/Archive/renamed.txt"));
        Assert.False(_drive.Exists("/Docs/a.txt"));
    }

    [Fact]
    public async Task A_new_path_in_the_same_folder_is_a_rename()
    {
        await Move(["/Docs/a.txt"], "/Docs/c.txt");

        Assert.True(_drive.Exists("/Docs/c.txt"));
        Assert.Equal("a.txt", Assert.Single(Assert.Single(_drive.Calls).Items).CurrentName);
    }

    [Fact]
    public async Task A_folder_moves_with_its_contents()
    {
        _drive.File("/Docs/Sub/inner.txt");

        await Move(["/Docs/Sub"], "/Archive");

        Assert.True(_drive.Exists("/Archive/Sub/inner.txt"));
    }

    [Fact]
    public async Task Changing_only_the_case_of_a_name_is_allowed()
    {
        await Move(["/Docs/a.txt"], "/Docs/A.txt");

        Assert.True(_drive.Exists("/Docs/A.txt"));
    }

    [Fact]
    public async Task The_same_source_given_twice_is_moved_once()
    {
        var plan = await Plan(["/Docs/a.txt", "Docs/a.txt", "/Docs/./a.txt"], "/Archive");

        Assert.True(plan.CanMove);
        Assert.Single(plan.Items);
    }

    [Fact]
    public async Task Moving_into_the_root_works()
    {
        await Move(["/Docs/a.txt"], "/");

        Assert.True(_drive.Exists("/a.txt"));
    }

    // ---- Rename mode ----

    [Fact]
    public async Task Rename_mode_refuses_a_name_taken_by_a_folder_instead_of_moving_into_it()
    {
        var plan = await Service.PlanAsync([P("/Docs/a.txt")], P("/Docs/Sub"), MoveMode.Rename, CancellationToken.None);

        Assert.Equal(MoveProblemKind.NameTaken, Assert.Single(plan.Problems).Kind);
        Assert.Contains("a folder", plan.Problems[0].Message);
    }

    [Fact]
    public async Task Move_mode_moves_into_that_folder()
    {
        await Move(["/Docs/a.txt"], "/Docs/Sub");

        Assert.True(_drive.Exists("/Docs/Sub/a.txt"));
    }

    // ---- Guardrails: nothing is overwritten, everything is checked first ----

    [Fact]
    public async Task A_taken_name_is_refused_and_nothing_is_moved_even_for_the_other_items()
    {
        _drive.File("/Archive/b.txt");

        var plan = await Plan(["/Docs/a.txt", "/Docs/b.txt"], "/Archive");

        var problem = Assert.Single(plan.Problems);
        Assert.Equal(MoveProblemKind.NameTaken, problem.Kind);
        Assert.Equal("/Archive/b.txt already exists (a file).", problem.Message);
        Assert.False(plan.CanMove);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service.ExecuteAsync(plan, null, CancellationToken.None));
        Assert.Empty(_drive.Calls);
    }

    [Fact]
    public async Task A_destination_that_is_a_file_is_never_overwritten()
    {
        var plan = await Plan(["/Docs/a.txt"], "/top.txt");

        Assert.Equal(MoveProblemKind.NotAFolder, Assert.Single(plan.Problems).Kind);
        Assert.Contains("nothing is ever overwritten", plan.Problems[0].Message);
    }

    [Fact]
    public async Task Several_sources_need_an_existing_folder()
    {
        var plan = await Plan(["/Docs/a.txt", "/Docs/b.txt"], "/Nowhere");

        Assert.Equal(MoveProblemKind.NotFound, Assert.Single(plan.Problems).Kind);
        Assert.Contains("must be an existing folder", plan.Problems[0].Message);
    }

    [Theory]
    [InlineData("/Nowhere/x.txt", nameof(MoveProblemKind.NotFound), "/Nowhere does not exist. Create the folder first.")]
    [InlineData("/top.txt/x.txt", nameof(MoveProblemKind.NotAFolder), "/top.txt is not a folder.")]
    public async Task The_folder_of_a_new_path_must_exist(string destination, string kind, string message)
    {
        var plan = await Plan(["/Docs/a.txt"], destination);

        Assert.Equal(new MoveProblem(Enum.Parse<MoveProblemKind>(kind), message), Assert.Single(plan.Problems));
    }

    [Fact]
    public async Task Every_missing_source_is_reported_and_nothing_is_moved()
    {
        var plan = await Plan(["/Docs/a.txt", "/Docs/missing1", "/missing2"], "/Archive");

        Assert.Equal(2, plan.Problems.Count);
        Assert.All(plan.Problems, p => Assert.Equal(MoveProblemKind.NotFound, p.Kind));
        Assert.False(plan.CanMove);
    }

    [Fact]
    public async Task An_item_already_at_the_target_is_reported()
    {
        var plan = await Plan(["/Docs/a.txt"], "/Docs");

        Assert.Equal(new MoveProblem(MoveProblemKind.AlreadyThere, "/Docs/a.txt is already /Docs/a.txt."), Assert.Single(plan.Problems));
    }

    [Theory]
    [InlineData("/Docs")]
    [InlineData("/Docs/Sub")]
    public async Task A_folder_cannot_move_into_itself_or_its_subfolders(string destination)
    {
        var plan = await Plan(["/Docs"], destination);

        Assert.Contains(plan.Problems, p => p.Kind == MoveProblemKind.IntoItself);
    }

    [Fact]
    public async Task A_folder_cannot_move_to_a_new_path_inside_itself()
    {
        var plan = await Plan(["/Docs"], "/Docs/Sub/Docs2");

        Assert.Equal(MoveProblemKind.IntoItself, Assert.Single(plan.Problems).Kind);
    }

    [Fact]
    public async Task Two_sources_that_would_get_the_same_name_are_refused()
    {
        _drive.File("/Archive/a.txt");
        _drive.File("/Docs/Sub/x.txt");
        _drive.Folder("/Other");
        _drive.File("/Other/x.txt");

        var plan = await Plan(["/Docs/Sub/x.txt", "/Other/x.txt"], "/Docs");

        var problem = Assert.Single(plan.Problems);
        Assert.Equal(MoveProblemKind.SameTarget, problem.Kind);
        Assert.Equal("/Docs/Sub/x.txt, /Other/x.txt would all become /Docs/x.txt.", problem.Message);
    }

    [Fact]
    public async Task An_item_in_the_trash_does_not_hold_its_name()
    {
        _drive.File("/Archive/a.txt", trashed: true);

        await Move(["/Docs/a.txt"], "/Archive");

        Assert.True(_drive.Exists("/Archive/a.txt"));
    }

    [Fact]
    public async Task A_source_found_with_a_name_that_then_fails_to_decrypt_is_refused()
    {
        _drive.UndecryptableOnResolve = _drive.Uid("/Docs/a.txt");

        var plan = await Plan(["/Docs/a.txt"], "/Archive");

        Assert.Equal(MoveProblemKind.NameNotDecryptable, Assert.Single(plan.Problems).Kind);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/Docs/..")]
    public async Task The_root_of_my_files_cannot_be_moved(string source)
    {
        var plan = await Plan(["/Docs/a.txt", source], "/Archive");

        Assert.Equal(MoveProblemKind.Usage, Assert.Single(plan.Problems).Kind);
    }

    [Fact]
    public async Task Problems_are_found_without_changing_anything()
    {
        _drive.File("/Archive/a.txt");

        await Plan(["/Docs/a.txt", "/Docs"], "/Docs/Sub");
        await Plan(["/Docs/a.txt"], "/Archive");

        Assert.Empty(_drive.Calls);
        Assert.True(_drive.Exists("/Docs/a.txt"));
    }

    // ---- Results from Proton Drive ----

    [Fact]
    public async Task A_failure_for_one_item_is_reported_and_the_others_still_move()
    {
        _drive.FailUids.Add(_drive.Uid("/Docs/b.txt"));
        var seen = new List<MoveItemResult>();

        var plan = await Plan(["/Docs/a.txt", "/Docs/b.txt"], "/Archive");
        var results = await Service.ExecuteAsync(plan, seen.Add, CancellationToken.None);

        Assert.Equal(results, seen);
        Assert.True(results.Single(r => r.Item.Name == "a.txt").Moved);
        Assert.Equal("server said no", results.Single(r => r.Item.Name == "b.txt").Error);
        Assert.True(_drive.Exists("/Docs/b.txt"));
    }

    [Fact]
    public async Task An_item_without_a_result_from_proton_drive_counts_as_failed()
    {
        _drive.SkipResultUids.Add(_drive.Uid("/Docs/b.txt"));

        var plan = await Plan(["/Docs/a.txt", "/Docs/b.txt"], "/Archive");
        var results = await Service.ExecuteAsync(plan, null, CancellationToken.None);

        Assert.Equal(2, results.Count);
        Assert.Contains("did not report", results.Single(r => r.Item.Name == "b.txt").Error);
    }

    // ---- Notes about synced folders ----

    [Fact]
    public async Task Notes_say_what_the_next_sync_does()
    {
        _drive.Folder("/Synced");
        _drive.File("/Synced/in.txt");
        _drive.Folder("/Synced/Deeper");
        var pair = Pair("/Synced", "/home/me/Synced");

        Assert.Equal(
            ["Note: /Synced/in.txt is in the folder synced with /home/me/Synced; the next sync moves the local copy too."],
            await Notes(["/Synced/in.txt"], "/Synced/Deeper", MoveMode.Move, pair));
        Assert.Equal(
            ["Note: /Synced/in.txt leaves the folder synced with /home/me/Synced; the next sync moves the local copy to that folder's local trash (.protondrive/trash)."],
            await Notes(["/Synced/in.txt"], "/Archive", MoveMode.Move, pair));
        Assert.Equal(
            ["Note: /Docs/a.txt moves into the folder synced with /home/me/Synced; the next sync downloads it there."],
            await Notes(["/Docs/a.txt"], "/Synced/Deeper", MoveMode.Move, pair));
        Assert.Equal(
            ["Note: /Synced is synced with /home/me/Synced; it stays synced after the move."],
            await Notes(["/Synced"], "/Archive", MoveMode.Move, pair));
        Assert.Empty(await Notes(["/Docs/a.txt"], "/Archive", MoveMode.Move, pair));
    }

    [Fact]
    public async Task Rename_notes_say_the_local_copy_is_renamed()
    {
        _drive.Folder("/Synced");
        _drive.File("/Synced/in.txt");

        Assert.Equal(
            ["Note: /Synced/in.txt is in the folder synced with /home/me/Synced; the next sync renames the local copy too."],
            await Notes(["/Synced/in.txt"], "/Synced/new.txt", MoveMode.Rename, Pair("/Synced", "/home/me/Synced")));
    }

    // ---- The command: messages and exit codes ----

    [Fact]
    public async Task The_command_prints_each_move_and_exits_0()
    {
        var (exitCode, output) = await Command(["/Docs/a.txt", "/Archive"], MoveMode.Move);

        Assert.Equal(0, exitCode);
        Assert.Equal("Moved /Docs/a.txt -> /Archive/a.txt", output);
    }

    [Fact]
    public async Task The_command_lists_the_problems_and_says_nothing_was_moved()
    {
        _drive.File("/Archive/a.txt");

        var (exitCode, output) = await Command(["/Docs/a.txt", "/Docs/missing", "/Archive"], MoveMode.Move);

        Assert.Equal(1, exitCode);
        Assert.EndsWith("Nothing was moved.", output);
        Assert.Contains("'missing' not found", output);
    }

    [Fact]
    public async Task Moving_the_root_is_a_usage_error()
    {
        var (exitCode, output) = await Command(["/", "/Archive"], MoveMode.Move);

        Assert.Equal(2, exitCode);
        Assert.Equal("The root of My files cannot be moved.", output);
    }

    [Fact]
    public async Task The_command_reports_partial_failures_with_exit_code_1()
    {
        _drive.FailUids.Add(_drive.Uid("/Docs/b.txt"));

        var (exitCode, output) = await Command(["/Docs/a.txt", "/Docs/b.txt", "/Archive"], MoveMode.Move);

        Assert.Equal(1, exitCode);
        Assert.Contains("Moved /Docs/a.txt -> /Archive/a.txt", output);
        Assert.Contains("Could not move /Docs/b.txt to /Archive/b.txt: server said no", output);
        Assert.EndsWith("1 of 2 could not be moved.", output);
    }

    [Fact]
    public async Task Rename_mode_uses_its_own_words()
    {
        var (exitCode, output) = await Command(["/Docs/a.txt", "/Docs/c.txt"], MoveMode.Rename);

        Assert.Equal(0, exitCode);
        Assert.Equal("Renamed /Docs/a.txt -> /Docs/c.txt", output);

        _drive.File("/Docs/d.txt");
        (exitCode, output) = await Command(["/Docs/c.txt", "/Docs/d.txt"], MoveMode.Rename);
        Assert.Equal(1, exitCode);
        Assert.EndsWith("Nothing was renamed.", output);
    }

    [Fact]
    public async Task The_command_prints_sync_notes_before_moving()
    {
        _drive.Folder("/Synced");
        var pair = Pair("/Synced", "/home/me/Synced");

        var (_, output) = await CommandCapture.RunAsync(
            () => MoveCommand.RunAsync(Service, ["/Docs/a.txt", "/Synced"], MoveMode.Move, () => [pair], CancellationToken.None),
            CancellationToken.None);

        var lines = output.Split(Environment.NewLine);
        Assert.StartsWith("Note: /Docs/a.txt moves into the folder synced", lines[0]);
        Assert.Equal("Moved /Docs/a.txt -> /Synced/a.txt", lines[1]);
    }

    // ---- Helpers ----

    private static RemotePath P(string path) => RemotePath.Parse(path);

    private Task<MovePlan> Plan(string[] sources, string destination) =>
        Service.PlanAsync(sources.Select(P).ToList(), P(destination), MoveMode.Move, CancellationToken.None);

    private async Task Move(string[] sources, string destination)
    {
        var plan = await Plan(sources, destination);
        Assert.Empty(plan.Problems);
        var results = await Service.ExecuteAsync(plan, null, CancellationToken.None);
        Assert.All(results, r => Assert.True(r.Moved));
    }

    private async Task<List<string>> Notes(string[] sources, string destination, MoveMode mode, SyncPair pair)
    {
        var plan = await Service.PlanAsync(sources.Select(P).ToList(), P(destination), mode, CancellationToken.None);
        Assert.Empty(plan.Problems);
        return MoveService.GetSyncNotes(plan, [pair]).ToList();
    }

    private Task<(int ExitCode, string Output)> Command(string[] arguments, MoveMode mode) =>
        CommandCapture.RunAsync(() => MoveCommand.RunAsync(Service, arguments, mode, () => [], CancellationToken.None), CancellationToken.None);

    private SyncPair Pair(string remotePath, string localPath) => new()
    {
        Id = "pair1",
        LocalPath = localPath,
        RemotePath = remotePath,
        RemoteRootUid = _drive.Uid(remotePath).ToString(),
    };

    /// <summary>
    /// "My files" in memory, resolving paths like <see cref="DriveBrowser"/> (folders walked through become the
    /// ancestors, trashed items are invisible) and applying moves to itself.
    /// </summary>
    private sealed class FakeMoveDrive : IMoveDrive
    {
        private readonly Dictionary<NodeUid, Node> _nodes = [];
        private int _next;

        public FakeMoveDrive()
        {
            RootUid = NewUid();
            _nodes[RootUid] = new FolderNode { Uid = RootUid, ParentUid = null, Name = "root", CreationTime = DateTime.UtcNow, NameAuthor = default(Author), KeyAuthor = default(Author), OwnedBy = new OwnedBy(), IsShared = false, IsSharedByUrl = false, DirectRole = MemberRole.Inherited, Errors = [] };
        }

        public NodeUid RootUid { get; }

        public List<(List<NodeMoveItem> Items, NodeUid Target)> Calls { get; } = [];

        public HashSet<NodeUid> FailUids { get; } = [];

        public HashSet<NodeUid> SkipResultUids { get; } = [];

        /// <summary>This node is found by name, but the copy returned from a lookup has an undecryptable name.</summary>
        public NodeUid? UndecryptableOnResolve { get; set; }

        public Node Folder(string path) => Add(path, isFolder: true, trashed: false, decryptable: true);

        public Node File(string path, bool trashed = false, bool decryptable = true) => Add(path, isFolder: false, trashed, decryptable);

        public NodeUid Uid(string path) => Find(P(path)) ?? throw new InvalidOperationException($"{path} is not in the fake drive.");

        public bool Exists(string path) => Find(P(path)) is not null;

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

            // Results in reverse order: callers must match them by node, not by position.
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
            var remote = P(path);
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
}
