using NSkyLabs.ProtonDrive.Cli.Terminal;
using Proton.Drive.Sdk.Nodes;

namespace NSkyLabs.ProtonDrive.Cli.Drive;

/// <summary>
/// <c>download &lt;remote-path&gt; &lt;local-folder&gt;</c>: saves a file into the local folder (created if missing, never
/// overwriting), or mirrors a folder's contents into a local folder that is empty or does not exist yet. The rules and
/// checks are in <see cref="DownloadService"/>; this prints its plan, shows the progress and prints the summary.
/// </summary>
internal static class DownloadCommand
{
    public static Task<int> RunAsync(
        AuthenticatedContext context,
        string remotePathArgument,
        string localFolderArgument,
        bool showProgress,
        CancellationToken cancellationToken)
    {
        var service = new DownloadService(new SdkDrive(DriveBrowser.Create(context)));
        return RunAsync(service, remotePathArgument, localFolderArgument, showProgress, cancellationToken);
    }

    /// <summary>The command with its Proton Drive given, so tests can run it on an in-memory tree.</summary>
    internal static async Task<int> RunAsync(
        DownloadService service,
        string remotePathArgument,
        string localFolderArgument,
        bool showProgress,
        CancellationToken cancellationToken)
    {
        var remotePath = RemotePath.Parse(remotePathArgument);
        var request = await service.PrepareAsync(remotePath, localFolderArgument, cancellationToken).ConfigureAwait(false);

        if (request.Node is FolderNode)
        {
            Console.Error.WriteLine($"Scanning {remotePath} ...");
        }

        var plan = await service.PlanAsync(request, cancellationToken).ConfigureAwait(false);

        foreach (var skipped in plan.Skipped)
        {
            Console.Error.WriteLine($"Skipping {skipped}");
        }

        DownloadResult result;
        await using (var progress = new TransferProgress("Downloaded", plan.Files.Count, plan.TotalBytes, showProgress))
        {
            result = await service.ExecuteAsync(plan, new ProgressObserver(progress), cancellationToken).ConfigureAwait(false);

            var summary = $"Downloaded {result.Succeeded} of {plan.Files.Count} file(s), {TransferProgress.FormatBytes(progress.TransferredBytes)} " +
                $"in {TransferProgress.FormatDuration(progress.Elapsed)} to {plan.LocalFolder}";
            if (plan.Skipped.Count > 0)
            {
                summary += $"; skipped {plan.Skipped.Count}";
            }

            if (result.Failed > 0)
            {
                summary += $"; {result.Failed} failed";
            }

            progress.WriteLine(summary);
        }

        return result.Failed == 0 ? 0 : 1;
    }

    /// <summary>Shows the download on the transfer display: one line per file in progress, and the log lines.</summary>
    private sealed class ProgressObserver(TransferProgress progress) : IDownloadObserver
    {
        public object? FileStarted(FileToDownload file) => progress.StartFile(file.RemotePath, file.ExpectedSize);

        public void Progress(object? token, long downloadedBytes) => ((TransferProgress.FileTransfer)token!).Report(downloadedBytes);

        public void Retrying(FileToDownload file, TimeSpan delay, string reason) =>
            progress.WriteLine($"Retrying {file.RemotePath} in {delay.TotalSeconds:0}s ({reason})");

        public void FileFinished(object? token, FileToDownload file, TransferFailure? failure)
        {
            progress.FinishFile((TransferProgress.FileTransfer)token!, succeeded: failure is null);
            if (failure is not null)
            {
                progress.WriteLine($"Failed {file.RemotePath}: {failure.Message}");
            }
        }
    }
}
