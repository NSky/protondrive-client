using Proton.Drive.Sdk.Nodes;
using Proton.Drive.Sdk.Nodes.Move;

namespace NSkyLabs.ProtonDrive.Cli.Drive;

/// <summary>The services' view of Proton Drive (<see cref="IMoveDrive"/>, <see cref="IDeleteDrive"/>), backed by the SDK.</summary>
internal sealed class SdkDrive(DriveBrowser browser) : IMoveDrive, IDeleteDrive
{
    public Task<Node> ResolveAsync(RemotePath path, List<Node> ancestors, CancellationToken cancellationToken) =>
        browser.ResolveAsync(path, cancellationToken, ancestors);

    public IAsyncEnumerable<Node> ListChildrenAsync(FolderNode folder, CancellationToken cancellationToken) =>
        browser.ListChildrenAsync(folder, cancellationToken);

    public IAsyncEnumerable<NodeMoveResult> MoveNodesAsync(IEnumerable<NodeMoveItem> items, NodeUid targetFolderUid, CancellationToken cancellationToken) =>
        browser.Client.MoveNodesAsync(items, targetFolderUid, cancellationToken);

    public IAsyncEnumerable<NodeActionResult> TrashNodesAsync(IReadOnlyList<NodeUid> uids, CancellationToken cancellationToken) =>
        browser.Client.TrashNodesAsync(uids, cancellationToken);

    public IAsyncEnumerable<NodeActionResult> DeleteNodesAsync(IReadOnlyList<NodeUid> uids, CancellationToken cancellationToken) =>
        browser.Client.DeleteNodesAsync(uids, cancellationToken);
}
