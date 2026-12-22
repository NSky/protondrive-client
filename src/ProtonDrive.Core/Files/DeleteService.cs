using NSkyLabs.ProtonDrive.Core.Diagnostics;
using NSkyLabs.ProtonDrive.Core.Drive;
using Proton.Drive.Sdk.Nodes;
using Proton.Sdk;

namespace NSkyLabs.ProtonDrive.Core.Files;

/// <summary>The parts of Proton Drive a deletion needs: <see cref="SdkDrive"/> in the app, an in-memory tree in tests.</summary>
internal interface IDeleteDrive
{
    /// <summary>Like <see cref="DriveBrowser.ResolveAsync"/>: the node, and the folders walked through (root to parent).</summary>
    Task<Node> ResolveAsync(RemotePath path, List<Node> ancestors, CancellationToken cancellationToken);

    IAsyncEnumerable<IdentifiedResult<NodeUid, Exception>> TrashNodesAsync(IReadOnlyList<NodeUid> uids, CancellationToken cancellationToken);

    /// <summary>Deletes items that are already in the trash, for good.</summary>
    IAsyncEnumerable<IdentifiedResult<NodeUid, Exception>> DeleteNodesAsync(IReadOnlyList<NodeUid> uids, CancellationToken cancellationToken);
}

public enum DeleteProblemKind
{
    /// <summary>The request itself is wrong (the root of My files, a path inside another one given). Exit code 2.</summary>
    Usage,

    /// <summary>A folder was given without <c>--recursive</c>. Exit code 2.</summary>
    FolderNeedsRecursive,

    /// <summary>A path does not exist.</summary>
    NotFound,
}

public sealed record DeleteProblem(DeleteProblemKind Kind, string Message);

internal sealed record DeletePlanItem(RemotePath Path, Node Node, IReadOnlySet<string> AncestorUids)
{
    public bool IsFolder => Node is FolderNode;
}

/// <summary>What a deletion would do, checked in full before anything changes. With any problems, nothing may be deleted.</summary>
internal sealed record DeletePlan(bool Permanent, IReadOnlyList<DeletePlanItem> Items, IReadOnlyList<DeleteProblem> Problems)
{
    public bool CanDelete => Problems.Count == 0 && Items.Count > 0;
}

/// <summary>The step a deletion failed at: moving to the trash, or (with <c>--permanent</c>) deleting from it.</summary>
public enum DeleteStep
{
    Trash,
    Delete,
}

internal sealed record DeleteItemResult(DeletePlanItem Item, DeleteStep? FailedAt, string? Error)
{
    public bool Done => Error is null;
}

/// <summary>
/// Moves files and folders on Proton Drive to the trash, or deletes them permanently, without printing anything:
/// the CLI's <c>DeleteCommand</c> and the MCP server show the results and ask for confirmation.
/// </summary>
/// <remarks>
/// <para><see cref="PlanAsync"/> resolves every path before anything changes: if one is missing, is the root, is inside
/// another path given, or is a folder without <c>recursive</c>, nothing is deleted.</para>
/// <para>A permanent deletion first moves the items to the trash, then deletes from the trash only the ones that got
/// there, as Proton Drive requires. An item Proton Drive gives no result for counts as failed, and is not deleted
/// from the trash.</para>
/// </remarks>
internal sealed class DeleteService(IDeleteDrive drive)
{
    public async Task<DeletePlan> PlanAsync(IReadOnlyList<RemotePath> pathArguments, bool recursive, bool permanent, CancellationToken cancellationToken)
    {
        var paths = pathArguments.DistinctBy(p => p.ToString(), StringComparer.Ordinal).ToList();

        if (CheckPaths(paths) is { } usage)
        {
            return new DeletePlan(permanent, [], [usage]);
        }

        // Every path is looked up, so every missing one is reported at once.
        var items = new List<DeletePlanItem>();
        var problems = new List<DeleteProblem>();
        foreach (var path in paths)
        {
            var ancestors = new List<Node>();
            try
            {
                var node = await drive.ResolveAsync(path, ancestors, cancellationToken).ConfigureAwait(false);
                items.Add(new DeletePlanItem(path, node, ancestors.Select(a => a.Uid.ToString()).ToHashSet(StringComparer.Ordinal)));
            }
            catch (RemotePathNotFoundException ex)
            {
                problems.Add(new DeleteProblem(DeleteProblemKind.NotFound, ex.Message));
            }
        }

        if (problems.Count == 0 && !recursive)
        {
            problems.AddRange(items.Where(i => i.IsFolder).Select(i => new DeleteProblem(DeleteProblemKind.FolderNeedsRecursive, $"{i.Path} is a folder.")));
        }

        return new DeletePlan(permanent, items, problems);
    }

    /// <summary>The checks that need only the paths themselves: nothing given, the root, a path inside another one.</summary>
    public static DeleteProblem? CheckPaths(IReadOnlyList<RemotePath> paths)
    {
        if (paths.Count == 0)
        {
            return new DeleteProblem(DeleteProblemKind.Usage, "Nothing to delete.");
        }

        if (paths.Any(p => p.IsRoot))
        {
            return new DeleteProblem(DeleteProblemKind.Usage, "Refusing to delete the root of My files.");
        }

        var distinct = paths.DistinctBy(p => p.ToString(), StringComparer.Ordinal).ToList();
        var nested = distinct.FirstOrDefault(p => distinct.Any(other => other != p && IsInside(p, other)));
        return nested is null
            ? null
            : new DeleteProblem(DeleteProblemKind.Usage, $"{nested} is inside another path given; list only the outer one.");
    }

    /// <summary>Carries out a plan without problems. The results are in the plan's order.</summary>
    public async Task<IReadOnlyList<DeleteItemResult>> ExecuteAsync(DeletePlan plan, CancellationToken cancellationToken)
    {
        if (!plan.CanDelete)
        {
            throw new InvalidOperationException("A deletion plan with problems cannot be carried out.");
        }

        var failures = new Dictionary<string, (DeleteStep Step, string Error)>(StringComparer.Ordinal);
        var uids = plan.Items.Select(i => i.Node.Uid).ToList();

        using (Activity.Begin(plan.Permanent ? "Deleting on Proton Drive" : "Moving to the Proton Drive trash"))
        {
            await CollectAsync(drive.TrashNodesAsync(uids, cancellationToken), uids, DeleteStep.Trash, failures).ConfigureAwait(false);

            if (plan.Permanent)
            {
                var trashed = uids.Where(uid => !failures.ContainsKey(uid.ToString())).ToList();
                if (trashed.Count > 0)
                {
                    await CollectAsync(drive.DeleteNodesAsync(trashed, cancellationToken), trashed, DeleteStep.Delete, failures).ConfigureAwait(false);
                }
            }
        }

        return plan.Items
            .Select(item => failures.TryGetValue(item.Node.Uid.ToString(), out var failure)
                ? new DeleteItemResult(item, failure.Step, failure.Error)
                : new DeleteItemResult(item, null, null))
            .ToList();
    }

    /// <summary>Explains what deleting the items means for the user's synced folders.</summary>
    public static IEnumerable<string> GetSyncNotes(DeletePlan plan, IReadOnlyList<SyncedFolder> pairs)
    {
        foreach (var pair in pairs)
        {
            foreach (var item in plan.Items)
            {
                if (item.Node.Uid.ToString() == pair.RemoteRootUid)
                {
                    yield return $"Note: {item.Path} is synced with {pair.LocalPath}. Syncing that folder will stop until the "
                        + "remote folder is restored or the pair is removed; local files are not touched.";
                }
                else if (item.AncestorUids.Contains(pair.RemoteRootUid))
                {
                    yield return $"Note: {item.Path} is inside a folder synced with {pair.LocalPath}. The next sync moves "
                        + "the local copy to that folder's local trash (.protondrive/trash).";
                }
            }
        }
    }

    /// <summary>Records the items of a batch that failed, or that Proton Drive gave no result for.</summary>
    private static async Task CollectAsync(
        IAsyncEnumerable<IdentifiedResult<NodeUid, Exception>> results,
        IReadOnlyList<NodeUid> requested,
        DeleteStep step,
        Dictionary<string, (DeleteStep, string)> failures)
    {
        var pending = requested.Select(u => u.ToString()).ToHashSet(StringComparer.Ordinal);

        await foreach (var result in results.ConfigureAwait(false))
        {
            var uid = result.Uid.ToString();
            if (!pending.Remove(uid))
            {
                continue;
            }

            if (result.TryGetError(out var error))
            {
                failures[uid] = (step, error.Message);
            }
        }

        foreach (var uid in pending)
        {
            failures[uid] = (step, "Proton Drive did not report a result for it.");
        }
    }

    internal static bool IsInside(RemotePath path, RemotePath folder) =>
        path.Segments.Count > folder.Segments.Count && folder.Segments.SequenceEqual(path.Segments.Take(folder.Segments.Count), StringComparer.Ordinal);
}
