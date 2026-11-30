using NSkyLabs.ProtonDrive.Cli.Terminal;

namespace NSkyLabs.ProtonDrive.Cli.Drive;

/// <summary>
/// <c>upload &lt;local-path&gt; [remote-folder]</c>: uploads a local file, or a local folder with everything in it, into an
/// existing remote folder. The rules and checks are in the library (<see cref="DriveFiles.UploadAsync"/>); this shows
/// the conflicts or the progress, and the summary.
/// </summary>
internal static class UploadCommand
{
    internal const int MaxConflictsShown = 20;

    public static async Task<int> RunAsync(
        DriveFiles files,
        string localPathArgument,
        string? remoteFolderArgument,
        bool showProgress,
        CancellationToken cancellationToken)
    {
        var remotePath = RemotePath.Parse(remoteFolderArgument).ToString();
        Console.Error.WriteLine($"Checking {remotePath} for existing items ...");

        await using var display = new TransferDisplay("Uploaded", showProgress);
        var outcome = await files.UploadAsync(localPathArgument, remotePath, display, cancellationToken).ConfigureAwait(false);

        if (outcome.Conflicts.Count > 0)
        {
            foreach (var skipped in outcome.Skipped)
            {
                Console.Error.WriteLine($"Skipping {skipped}");
            }

            Console.Error.WriteLine($"{outcome.Conflicts.Count} item(s) already exist on Proton Drive:");
            foreach (var conflict in outcome.Conflicts.Take(MaxConflictsShown))
            {
                Console.Error.WriteLine($"  {conflict}");
            }

            if (outcome.Conflicts.Count > MaxConflictsShown)
            {
                Console.Error.WriteLine($"  ... and {outcome.Conflicts.Count - MaxConflictsShown} more");
            }

            Console.Error.WriteLine("Nothing was uploaded.");
            return 1;
        }

        if (outcome.StoppedBecause is { } reason)
        {
            display.WriteLine(reason);
            return 1;
        }

        display.WriteLine(display.Summary(outcome));
        return outcome.Succeeded ? 0 : 1;
    }
}
