using NSkyLabs.ProtonDrive.Core.Diagnostics;
using NSkyLabs.ProtonDrive.Core.Drive;
using Proton.Drive.Sdk;
using Proton.Drive.Sdk.Nodes;
using Proton.Sdk;

namespace NSkyLabs.ProtonDrive.Core.Files;

/// <summary>The parts of Proton Drive <c>mkdir</c> needs: <see cref="SdkDrive"/> in the app, an in-memory tree in tests.</summary>
internal interface IMkdirDrive
{
    /// <summary>Like <see cref="DriveBrowser.ResolveAsync"/>; used for the root of My files.</summary>
    Task<Node> ResolveAsync(RemotePath path, List<Node> ancestors, CancellationToken cancellationToken);

    /// <summary>A folder's children, without items in the trash (they do not hold their names).</summary>
    IAsyncEnumerable<Node> ListChildrenAsync(NodeUid folderUid, CancellationToken cancellationToken);

    /// <summary>Creates a folder; throws <see cref="NodeWithSameNameExistsException"/> if the name is taken.</summary>
    Task<NodeUid> CreateFolderAsync(NodeUid parentUid, string name, DateTimeOffset? lastModificationTime, CancellationToken cancellationToken);
}

/// <summary>One path given to <c>mkdir</c>: the folders created for it (parents first), or why it failed.</summary>
/// <param name="Created">Paths created, including parents created with <c>--parents</c>; empty if all existed.</param>
internal sealed record MkdirResult(RemotePath Path, IReadOnlyList<string> Created, string? Error)
{
    public bool Succeeded => Error is null;
}

/// <summary>
/// Creates folders on Proton Drive, like <c>mkdir</c>, without printing anything: <see cref="MkdirCommand"/> and the MCP
/// server show the results.
/// </summary>
/// <remarks>
/// <para>Each path is handled on its own, as with <c>mkdir</c>: one that fails does not stop the others. Without
/// <c>parents</c>, the parent folder must exist and the path must not. With it, missing parent folders are created
/// too, and a folder that already exists is fine.</para>
/// <para>A name taken by a file is never replaced, and a name that appears on Proton Drive while the folder is being
/// created is reported, not replaced. Items in the trash do not hold their names: a folder can be created where a
/// trashed item had the same name. The root of My files always exists.</para>
/// </remarks>
internal sealed class MkdirService(IMkdirDrive drive)
{
    public async Task<IReadOnlyList<MkdirResult>> CreateAsync(
        IReadOnlyList<RemotePath> pathArguments,
        bool parents,
        Action<MkdirResult>? onResult,
        CancellationToken cancellationToken)
    {
        var paths = pathArguments.DistinctBy(p => p.ToString(), StringComparer.Ordinal).ToList();
        var results = new List<MkdirResult>();

        void Report(MkdirResult result)
        {
            results.Add(result);
            onResult?.Invoke(result);
        }

        var root = await drive.ResolveAsync(RemotePath.Root, [], cancellationToken).ConfigureAwait(false);

        // Folders known to exist, by path, so paths with a common parent are looked up once.
        var folders = new Dictionary<string, NodeUid>(StringComparer.Ordinal) { ["/"] = root.Uid };

        using var activity = Activity.Begin("Creating folders on Proton Drive", "folders");
        activity.SetTotal(paths.Count);

        foreach (var path in paths)
        {
            var created = new List<string>();
            string? error = null;

            if (path.IsRoot)
            {
                error = "The root of My files already exists.";
            }
            else
            {
                try
                {
                    await CreateOneAsync(path, parents, folders, created, cancellationToken).ConfigureAwait(false);
                }
                catch (MkdirException ex)
                {
                    error = ex.Message;
                }
            }

            Report(new MkdirResult(path, created, error));
            activity.Increment();
        }

        return results;
    }

    private async Task CreateOneAsync(RemotePath path, bool parents, Dictionary<string, NodeUid> folders, List<string> created, CancellationToken cancellationToken)
    {
        var parentUid = folders["/"];
        var current = "";

        for (var i = 0; i < path.Segments.Count; i++)
        {
            var name = path.Segments[i];
            var isLast = i == path.Segments.Count - 1;
            current += "/" + name;

            if (folders.TryGetValue(current, out var known))
            {
                if (isLast && !parents)
                {
                    throw new MkdirException($"{current} already exists.");
                }

                parentUid = known;
                continue;
            }

            switch (await FindChildAsync(parentUid, name, cancellationToken).ConfigureAwait(false))
            {
                case FolderNode folder:
                    if (isLast && !parents)
                    {
                        throw new MkdirException($"{current} already exists.");
                    }

                    folders[current] = folder.Uid;
                    parentUid = folder.Uid;
                    continue;

                case { }:
                    throw new MkdirException($"{current} already exists and is a file.");
            }

            if (!isLast && !parents)
            {
                throw new MkdirException($"{current} does not exist. Use --parents (-p) to create missing parent folders.");
            }

            try
            {
                parentUid = await drive.CreateFolderAsync(parentUid, name, lastModificationTime: null, cancellationToken).ConfigureAwait(false);
                folders[current] = parentUid;
                created.Add(current);
            }
            catch (NodeWithSameNameExistsException)
            {
                throw new MkdirException($"{current} appeared on Proton Drive meanwhile. Nothing was replaced.");
            }
        }
    }

    /// <summary>The child with this name that is not in the trash, or null.</summary>
    private async Task<Node?> FindChildAsync(NodeUid folderUid, string name, CancellationToken cancellationToken)
    {
        await foreach (var child in drive.ListChildrenAsync(folderUid, cancellationToken).ConfigureAwait(false))
        {
            if (child.Name.TryGetValue(out var childName) && string.Equals(childName, name, StringComparison.Ordinal))
            {
                return child;
            }
        }

        return null;
    }

    private sealed class MkdirException(string message) : Exception(message);
}
