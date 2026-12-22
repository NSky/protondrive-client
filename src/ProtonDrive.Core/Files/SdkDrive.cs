using NSkyLabs.ProtonDrive.Core.Drive;
using Proton.Drive.Sdk.Nodes.Move;
using Proton.Drive.Sdk.Nodes;
using Proton.Drive.Sdk;
using Proton.Sdk;

namespace NSkyLabs.ProtonDrive.Core.Files;

/// <summary>
/// The services' view of Proton Drive (<see cref="IMoveDrive"/>, <see cref="IDeleteDrive"/>, <see cref="IUploadDrive"/>,
/// <see cref="IDownloadDrive"/>, <see cref="IMkdirDrive"/>), backed by the SDK.
/// </summary>
/// <summary>Everything the public API needs from Proton Drive: all the services' views in one.</summary>
internal interface IDriveBackend : IMoveDrive, IDeleteDrive, IUploadDrive, IDownloadDrive, IMkdirDrive;

internal sealed class SdkDrive(DriveBrowser browser) : IDriveBackend
{
    private const int MaxAttemptsPerFile = 4;

    public Task<Node> ResolveAsync(RemotePath path, List<Node> ancestors, CancellationToken cancellationToken) =>
        browser.ResolveAsync(path, cancellationToken, ancestors);

    public IAsyncEnumerable<Node> ListChildrenAsync(FolderNode folder, CancellationToken cancellationToken) =>
        browser.ListChildrenAsync(folder, cancellationToken);

    public async IAsyncEnumerable<Node> ListChildrenAsync(NodeUid folderUid, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var childUids = browser.Client.EnumerateFolderChildrenNodeUidsAsync(folderUid, cancellationToken);
        await foreach (var child in browser.Client.EnumerateNodesAsync(childUids, cancellationToken).ExistingNodesAsync(cancellationToken).ConfigureAwait(false))
        {
            if (child.TrashTime is null)
            {
                yield return child;
            }
        }
    }

    public IAsyncEnumerable<IdentifiedResult<NodeUid, Exception>> MoveNodesAsync(IEnumerable<NodeMoveItem> items, NodeUid targetFolderUid, CancellationToken cancellationToken) =>
        browser.Client.MoveNodesAsync(items, targetFolderUid, cancellationToken);

    public IAsyncEnumerable<IdentifiedResult<NodeUid, Exception>> TrashNodesAsync(IReadOnlyList<NodeUid> uids, CancellationToken cancellationToken) =>
        browser.Client.TrashNodesAsync(uids, cancellationToken);

    public IAsyncEnumerable<IdentifiedResult<NodeUid, Exception>> DeleteNodesAsync(IReadOnlyList<NodeUid> uids, CancellationToken cancellationToken) =>
        browser.Client.DeleteNodesAsync(uids, cancellationToken);

    public async Task<NodeUid> CreateFolderAsync(NodeUid parentUid, string name, DateTimeOffset? lastModificationTime, CancellationToken cancellationToken)
    {
        var created = await browser.Client.CreateFolderAsync(parentUid, name, lastModificationTime, cancellationToken).ConfigureAwait(false);
        return created.Uid;
    }

    public async Task UploadFileAsync(UploadFileRequest request, CancellationToken cancellationToken)
    {
        var metadata = new FileUploadMetadata { LastModificationTime = request.LastModificationTime };

        using var uploader = await browser.Client.GetFileUploaderAsync(
                request.ParentUid,
                request.Name,
                request.MediaType,
                request.File.Length,
                metadata,
                overrideExistingDraftByOtherClient: false,
                cancellationToken)
            .ConfigureAwait(false);

        var controller = uploader.UploadFromFile(
            request.File.FullName,
            thumbnails: [],
            (uploaded, _) => request.OnProgress(uploaded),
            expectedSha1Provider: null,
            cancellationToken);

        await using (controller.ConfigureAwait(false))
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await controller.Completion.ConfigureAwait(false);
                    break;
                }
                catch (Exception ex) when (controller.IsPaused && attempt < MaxAttemptsPerFile && !cancellationToken.IsCancellationRequested)
                {
                    // The SDK pauses uploads that failed in a resumable way (e.g. a network error).
                    var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt));
                    request.OnRetry(delay, ex);
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    controller.Resume();
                }
            }
        }
    }

    public Task WalkAsync<TContext>(FolderNode root, TContext rootContext, Func<Node, TContext, TContext?> visit, CancellationToken cancellationToken)
        where TContext : class =>
        RemoteTreeWalker.WalkAsync(browser.Client, root, rootContext, visit, cancellationToken);

    public async Task DownloadFileAsync(DownloadFileRequest request, CancellationToken cancellationToken)
    {
        using var downloader = await browser.Client.GetFileDownloaderAsync(request.File.ActiveRevision.Uid, cancellationToken).ConfigureAwait(false);
        var controller = downloader.DownloadToStream(request.Output, (written, _) => request.OnProgress(written), cancellationToken);

        await using (controller.ConfigureAwait(false))
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await controller.Completion.ConfigureAwait(false);
                    break;
                }
                catch (Exception ex) when (controller.IsPaused && attempt < MaxAttemptsPerFile && !cancellationToken.IsCancellationRequested)
                {
                    // The SDK pauses downloads that failed in a resumable way (e.g. a network error).
                    var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt));
                    request.OnRetry(delay, ex);
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    controller.Resume();
                }
            }
        }
    }
}
