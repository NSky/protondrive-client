using NSkyLabs.ProtonDrive.Cli.Terminal;

namespace NSkyLabs.ProtonDrive.Cli.Drive;

/// <summary>
/// <c>upload &lt;local-path&gt; [remote-folder]</c>: uploads a local file, or a local folder with everything in it, into an
/// existing remote folder. The rules and checks are in <see cref="UploadService"/>; this prints its plan, shows the
/// progress and prints the summary.
/// </summary>
internal static class UploadCommand
{
    internal const int MaxConflictsShown = 20;

    public static Task<int> RunAsync(
        AuthenticatedContext context,
        string localPathArgument,
        string? remoteFolderArgument,
        bool showProgress,
        CancellationToken cancellationToken)
    {
        var service = new UploadService(new SdkDrive(DriveBrowser.Create(context)));
        return RunAsync(service, localPathArgument, remoteFolderArgument, showProgress, cancellationToken);
    }

    /// <summary>The command with its Proton Drive given, so tests can run it on an in-memory tree.</summary>
    internal static async Task<int> RunAsync(
        UploadService service,
        string localPathArgument,
        string? remoteFolderArgument,
        bool showProgress,
        CancellationToken cancellationToken)
    {
        var remotePath = RemotePath.Parse(remoteFolderArgument);
        var request = await service.PrepareAsync(localPathArgument, remotePath, cancellationToken).ConfigureAwait(false);

        Console.Error.WriteLine($"Checking {remotePath} for existing items ...");
        var plan = await service.PlanAsync(request, cancellationToken).ConfigureAwait(false);

        foreach (var skipped in plan.Skipped)
        {
            Console.Error.WriteLine($"Skipping {skipped}");
        }

        if (plan.Conflicts.Count > 0)
        {
            Console.Error.WriteLine($"{plan.Conflicts.Count} item(s) already exist on Proton Drive:");
            foreach (var conflict in plan.Conflicts.Take(MaxConflictsShown))
            {
                Console.Error.WriteLine($"  {conflict}");
            }

            if (plan.Conflicts.Count > MaxConflictsShown)
            {
                Console.Error.WriteLine($"  ... and {plan.Conflicts.Count - MaxConflictsShown} more");
            }

            Console.Error.WriteLine("Nothing was uploaded.");
            return 1;
        }

        UploadResult result;
        await using (var progress = new TransferProgress("Uploaded", plan.Files.Count, plan.TotalBytes, showProgress))
        {
            result = await service.ExecuteAsync(plan, new ProgressObserver(progress), cancellationToken).ConfigureAwait(false);
            if (result.StoppedBecause is { } reason)
            {
                progress.WriteLine(reason);
                return 1;
            }

            var summary = $"Uploaded {result.Succeeded} of {plan.Files.Count} file(s), {TransferProgress.FormatBytes(progress.TransferredBytes)} " +
                $"in {TransferProgress.FormatDuration(progress.Elapsed)} to {remotePath}";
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

    /// <summary>Shows the upload on the transfer display: one line per file in progress, and the log lines.</summary>
    private sealed class ProgressObserver(TransferProgress progress) : IUploadObserver
    {
        public void FoldersCreated(int count) => progress.WriteLine($"Created {count} folder(s).");

        public object? FileStarted(FileToUpload file) => progress.StartFile(file.RemoteDisplayPath, file.File.Length);

        public void Progress(object? token, long uploadedBytes) => ((TransferProgress.FileTransfer)token!).Report(uploadedBytes);

        public void Retrying(FileToUpload file, TimeSpan delay, string reason) =>
            progress.WriteLine($"Retrying {file.RemoteDisplayPath} in {delay.TotalSeconds:0}s ({reason})");

        public void FileFinished(object? token, FileToUpload file, TransferFailure? failure)
        {
            progress.FinishFile((TransferProgress.FileTransfer)token!, succeeded: failure is null);
            if (failure is not null)
            {
                progress.WriteLine($"Failed {file.RemoteDisplayPath}: {failure.Message}");
            }
        }
    }
}
