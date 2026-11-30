using NSkyLabs.ProtonDrive.Core.Diagnostics;
using NSkyLabs.ProtonDrive.Sync;
using Proton.Drive.Sdk.Nodes;
using Proton.Drive.Sdk.Nodes.Move;
using Proton.Sdk;

namespace NSkyLabs.ProtonDrive.Cli.Drive;

/// <summary>The parts of Proton Drive a move needs: <see cref="DriveBrowser"/> in the app, an in-memory tree in tests.</summary>
internal interface IMoveDrive
{
    /// <summary>Like <see cref="DriveBrowser.ResolveAsync"/>: the node, and the folders walked through (root to parent).</summary>
    Task<Node> ResolveAsync(RemotePath path, List<Node> ancestors, CancellationToken cancellationToken);

    /// <summary>A folder's children, without items in the trash (they do not hold their names).</summary>
    IAsyncEnumerable<Node> ListChildrenAsync(FolderNode folder, CancellationToken cancellationToken);

    IAsyncEnumerable<NodeMoveResult> MoveNodesAsync(IEnumerable<NodeMoveItem> items, NodeUid targetFolderUid, CancellationToken cancellationToken);
}

internal sealed class SdkMoveDrive(DriveBrowser browser) : IMoveDrive
{
    public Task<Node> ResolveAsync(RemotePath path, List<Node> ancestors, CancellationToken cancellationToken) =>
        browser.ResolveAsync(path, cancellationToken, ancestors);

    public IAsyncEnumerable<Node> ListChildrenAsync(FolderNode folder, CancellationToken cancellationToken) =>
        browser.ListChildrenAsync(folder, cancellationToken);

    public IAsyncEnumerable<NodeMoveResult> MoveNodesAsync(IEnumerable<NodeMoveItem> items, NodeUid targetFolderUid, CancellationToken cancellationToken) =>
        browser.Client.MoveNodesAsync(items, targetFolderUid, cancellationToken);
}

/// <summary>The words used in messages, and whether the destination is always the new path.</summary>
/// <param name="DestinationIsNewPath">
/// True for <c>rename</c>: the destination is never a folder to move into, even when a folder of that name exists.
/// </param>
internal sealed record MoveMode(string Verb, string Past, string Progressive, bool DestinationIsNewPath)
{
    public static MoveMode Move { get; } = new("move", "moved", "Moving", DestinationIsNewPath: false);

    public static MoveMode Rename { get; } = new("rename", "renamed", "Renaming", DestinationIsNewPath: true);

    public string PastCapitalized => char.ToUpperInvariant(Past[0]) + Past[1..];
}

internal enum MoveProblemKind
{
    /// <summary>The request itself cannot be done (moving the root of My files). Exit code 2.</summary>
    Usage,

    /// <summary>A source, the destination or its parent folder does not exist.</summary>
    NotFound,

    /// <summary>The destination, or the folder it would go in, is a file.</summary>
    NotAFolder,

    /// <summary>A source's name cannot be decrypted, so the move cannot name it.</summary>
    NameNotDecryptable,

    /// <summary>A folder would move into itself or one of its subfolders.</summary>
    IntoItself,

    /// <summary>The item already has the target path.</summary>
    AlreadyThere,

    /// <summary>The target name is taken by another item: nothing is ever overwritten.</summary>
    NameTaken,

    /// <summary>Several sources would get the same target path.</summary>
    SameTarget,
}

internal sealed record MoveProblem(MoveProblemKind Kind, string Message);

/// <summary>One item to move: where it is, and the name it gets in the target folder.</summary>
internal sealed record MovePlanItem(RemotePath Source, Node Node, string Name, string TargetName, string Target, IReadOnlySet<string> AncestorUids);

/// <summary>
/// What a move would do, checked in full before anything changes. With any <see cref="Problems"/>, nothing may be
/// moved.
/// </summary>
internal sealed record MovePlan(
    MoveMode Mode,
    IReadOnlyList<MovePlanItem> Items,
    FolderNode? TargetFolder,
    RemotePath? TargetFolderPath,
    IReadOnlySet<string> DestinationAncestorUids,
    IReadOnlyList<MoveProblem> Problems)
{
    public bool CanMove => Problems.Count == 0 && TargetFolder is not null;

    public static MovePlan Refused(MoveMode mode, params MoveProblem[] problems) =>
        new(mode, [], null, null, new HashSet<string>(StringComparer.Ordinal), problems);
}

internal sealed record MoveItemResult(MovePlanItem Item, string? Error)
{
    public bool Moved => Error is null;
}

/// <summary>
/// Moves or renames files and folders on Proton Drive, like <c>mv</c>, without printing anything: <see cref="MoveCommand"/>,
/// <see cref="RenameCommand"/> and the MCP server show the results.
/// </summary>
/// <remarks>
/// <para>If the destination is an existing folder (and the mode allows it), the sources are moved into it and keep their
/// names. Otherwise there must be one source, and the destination is its new path: the parent folder must exist, and
/// the last part is the new name (a rename when the parent is the same).</para>
/// <para>Nothing is ever overwritten. <see cref="PlanAsync"/> checks every path and every target name first and
/// changes nothing; <see cref="ExecuteAsync"/> refuses a plan with problems.</para>
/// </remarks>
internal sealed class MoveService(IMoveDrive drive)
{
    public async Task<MovePlan> PlanAsync(IReadOnlyList<RemotePath> sourcePaths, RemotePath destinationPath, MoveMode mode, CancellationToken cancellationToken)
    {
        var sources = sourcePaths.DistinctBy(p => p.ToString(), StringComparer.Ordinal).ToList();
        if (sources.Count == 0)
        {
            return MovePlan.Refused(mode, new MoveProblem(MoveProblemKind.Usage, $"Nothing to {mode.Verb}."));
        }

        if (sources.Any(p => p.IsRoot))
        {
            return MovePlan.Refused(mode, new MoveProblem(MoveProblemKind.Usage, $"The root of My files cannot be {mode.Past}."));
        }

        // The destination: an existing folder to move into, or (one source) a new path.
        var destinationAncestors = new List<Node>();
        FolderNode targetFolder;
        RemotePath targetFolderPath;
        string? newName = null;

        var destination = mode.DestinationIsNewPath
            ? null
            : await TryResolveAsync(destinationPath, destinationAncestors, cancellationToken).ConfigureAwait(false);

        if (destination is FolderNode folder)
        {
            targetFolder = folder;
            targetFolderPath = destinationPath;
            destinationAncestors.Add(folder);
        }
        else if (destination is not null)
        {
            return MovePlan.Refused(mode, new MoveProblem(
                MoveProblemKind.NotAFolder,
                $"{destinationPath} already exists and is not a folder; nothing is ever overwritten."));
        }
        else if (sources.Count > 1)
        {
            return MovePlan.Refused(mode, new MoveProblem(
                MoveProblemKind.NotFound,
                $"{destinationPath} does not exist. To {mode.Verb} several items, the destination must be an existing folder."));
        }
        else if (destinationPath.IsRoot)
        {
            // Only reachable in rename mode: "/" is not a new path.
            return MovePlan.Refused(mode, new MoveProblem(MoveProblemKind.Usage, $"The root of My files cannot be the new path."));
        }
        else
        {
            targetFolderPath = Parent(destinationPath);
            destinationAncestors.Clear();
            var parent = await TryResolveAsync(targetFolderPath, destinationAncestors, cancellationToken).ConfigureAwait(false);
            if (parent is not FolderNode parentFolder)
            {
                return MovePlan.Refused(mode, parent is null
                    ? new MoveProblem(MoveProblemKind.NotFound, $"{targetFolderPath} does not exist. Create the folder first.")
                    : new MoveProblem(MoveProblemKind.NotAFolder, $"{targetFolderPath} is not a folder."));
            }

            targetFolder = parentFolder;
            newName = destinationPath.Segments[^1];
            destinationAncestors.Add(parentFolder);
        }

        // The sources: all of them are looked up, so every missing one is reported at once.
        var items = new List<MovePlanItem>();
        var sourceProblems = new List<MoveProblem>();
        foreach (var source in sources)
        {
            var ancestors = new List<Node>();
            Node node;
            try
            {
                node = await drive.ResolveAsync(source, ancestors, cancellationToken).ConfigureAwait(false);
            }
            catch (RemotePathNotFoundException ex)
            {
                sourceProblems.Add(new MoveProblem(MoveProblemKind.NotFound, ex.Message));
                continue;
            }

            if (!node.Name.TryGetValue(out var name))
            {
                sourceProblems.Add(new MoveProblem(
                    MoveProblemKind.NameNotDecryptable,
                    $"{source}: the name cannot be decrypted, so it cannot be {mode.Past}."));
                continue;
            }

            var targetName = newName ?? name;
            items.Add(new MovePlanItem(
                source,
                node,
                name,
                targetName,
                Combine(targetFolderPath, targetName),
                ancestors.Select(a => a.Uid.ToString()).ToHashSet(StringComparer.Ordinal)));
        }

        var destinationChain = destinationAncestors.Select(a => a.Uid.ToString()).ToHashSet(StringComparer.Ordinal);
        if (sourceProblems.Count > 0)
        {
            return new MovePlan(mode, items, null, targetFolderPath, destinationChain, sourceProblems);
        }

        var problems = await FindProblemsAsync(items, targetFolder, targetFolderPath, destinationChain, cancellationToken).ConfigureAwait(false);
        return new MovePlan(mode, items, targetFolder, targetFolderPath, destinationChain, problems);
    }

    /// <summary>
    /// Moves the items of a plan without problems, reporting each result as it arrives. Items Proton Drive gives no
    /// result for are reported as failed.
    /// </summary>
    public async Task<IReadOnlyList<MoveItemResult>> ExecuteAsync(MovePlan plan, Action<MoveItemResult>? onResult, CancellationToken cancellationToken)
    {
        if (!plan.CanMove)
        {
            throw new InvalidOperationException("A move plan with problems cannot be carried out.");
        }

        var results = new List<MoveItemResult>();
        var pending = plan.Items.ToDictionary(i => i.Node.Uid.ToString(), StringComparer.Ordinal);

        void Report(MoveItemResult result)
        {
            results.Add(result);
            onResult?.Invoke(result);
        }

        using (var activity = Activity.Begin($"{plan.Mode.Progressive} on Proton Drive", "items"))
        {
            activity.SetTotal(plan.Items.Count);
            var requests = plan.Items.Select(i => new NodeMoveItem(i.Node.Uid, i.Node.ParentUid!.Value, i.Name, i.TargetName)).ToList();

            await foreach (var result in drive.MoveNodesAsync(requests, plan.TargetFolder!.Uid, cancellationToken).ConfigureAwait(false))
            {
                if (!pending.Remove(result.NodeUid.ToString(), out var item))
                {
                    continue;
                }

                activity.Increment();
                Report(new MoveItemResult(item, result.Result.TryGetError(out var error) ? error.Message : null));
            }
        }

        foreach (var item in plan.Items.Where(i => pending.ContainsKey(i.Node.Uid.ToString())))
        {
            Report(new MoveItemResult(item, "Proton Drive did not report a result for it."));
        }

        return results;
    }

    /// <summary>Explains what the move means for the user's synced folders.</summary>
    public static IEnumerable<string> GetSyncNotes(MovePlan plan, IReadOnlyList<SyncPair> pairs)
    {
        foreach (var pair in pairs)
        {
            foreach (var item in plan.Items)
            {
                var isRoot = item.Node.Uid.ToString() == pair.RemoteRootUid;
                var fromInside = item.AncestorUids.Contains(pair.RemoteRootUid);
                var toInside = plan.DestinationAncestorUids.Contains(pair.RemoteRootUid);

                if (isRoot)
                {
                    yield return $"Note: {item.Source} is synced with {pair.LocalPath}; it stays synced after the {plan.Mode.Verb}.";
                }
                else if (fromInside && toInside)
                {
                    yield return $"Note: {item.Source} is in the folder synced with {pair.LocalPath}; the next sync "
                        + $"{(plan.Mode == MoveMode.Rename ? "renames" : "moves")} the local copy too.";
                }
                else if (fromInside)
                {
                    yield return $"Note: {item.Source} leaves the folder synced with {pair.LocalPath}; the next sync moves the local copy to "
                        + "that folder's local trash (.protondrive/trash).";
                }
                else if (toInside)
                {
                    yield return $"Note: {item.Source} moves into the folder synced with {pair.LocalPath}; the next sync downloads it there.";
                }
            }
        }
    }

    private async Task<List<MoveProblem>> FindProblemsAsync(
        List<MovePlanItem> items,
        FolderNode targetFolder,
        RemotePath targetFolderPath,
        IReadOnlySet<string> destinationChain,
        CancellationToken cancellationToken)
    {
        var problems = new List<MoveProblem>();

        // Names in the target folder. Items in the trash are left out: they do not hold their names.
        var taken = new Dictionary<string, Node>(StringComparer.Ordinal);
        await foreach (var child in drive.ListChildrenAsync(targetFolder, cancellationToken).ConfigureAwait(false))
        {
            if (child.Name.TryGetValue(out var name))
            {
                taken[name] = child;
            }
        }

        foreach (var item in items)
        {
            var uid = item.Node.Uid.ToString();

            if (item.Node is FolderNode && destinationChain.Contains(uid))
            {
                problems.Add(new MoveProblem(MoveProblemKind.IntoItself, $"{item.Source} cannot be moved into itself ({item.Target})."));
            }
            else if (taken.TryGetValue(item.TargetName, out var existing))
            {
                problems.Add(existing.Uid == item.Node.Uid
                    ? new MoveProblem(MoveProblemKind.AlreadyThere, $"{item.Source} is already {item.Target}.")
                    : new MoveProblem(MoveProblemKind.NameTaken, $"{item.Target} already exists ({(existing is FolderNode ? "a folder" : "a file")})."));
            }
        }

        foreach (var duplicate in items.GroupBy(i => i.TargetName, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            problems.Add(new MoveProblem(
                MoveProblemKind.SameTarget,
                $"{string.Join(", ", duplicate.Select(i => i.Source))} would all become {Combine(targetFolderPath, duplicate.Key)}."));
        }

        return problems;
    }

    private async Task<Node?> TryResolveAsync(RemotePath path, List<Node> ancestors, CancellationToken cancellationToken)
    {
        try
        {
            return await drive.ResolveAsync(path, ancestors, cancellationToken).ConfigureAwait(false);
        }
        catch (RemotePathNotFoundException)
        {
            return null;
        }
    }

    internal static RemotePath Parent(RemotePath path) => RemotePath.Parse(string.Join('/', path.Segments.Take(path.Segments.Count - 1)));

    internal static string Combine(RemotePath folder, string name) => folder.IsRoot ? "/" + name : $"{folder}/{name}";
}
