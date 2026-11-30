using NSkyLabs.ProtonDrive.Cli.Terminal;

namespace NSkyLabs.ProtonDrive.Cli.Drive;

/// <summary>
/// <c>download &lt;remote-path&gt; &lt;local-folder&gt;</c>: saves a file into the local folder (created if missing, never
/// overwriting), or mirrors a folder's contents into a local folder that is empty or does not exist yet. The rules and
/// checks are in the library (<see cref="DriveFiles.DownloadAsync"/>); this shows the progress and the summary.
/// </summary>
internal static class DownloadCommand
{
    public static async Task<int> RunAsync(
        DriveFiles files,
        string remotePathArgument,
        string localFolderArgument,
        bool showProgress,
        CancellationToken cancellationToken)
    {
        await using var display = new TransferDisplay("Downloaded", showProgress);
        var outcome = await files.DownloadAsync(remotePathArgument, localFolderArgument, display, cancellationToken).ConfigureAwait(false);

        display.WriteLine(display.Summary(outcome));
        return outcome.Succeeded ? 0 : 1;
    }
}
