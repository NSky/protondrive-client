using NSkyLabs.ProtonDrive.Cli.Terminal;

namespace NSkyLabs.ProtonDrive.Cli.Drive;

/// <summary>
/// <c>delete &lt;remote-path&gt;... [-r] [--permanent] [--yes]</c>: moves files and folders to the Proton Drive trash,
/// or deletes them permanently. The rules and checks are in the library (<see cref="DriveFiles.PlanDeletionAsync"/>);
/// this lists what will be deleted, asks for confirmation and prints the results.
/// </summary>
/// <remarks>
/// Unless --yes is given, the items are listed and the user confirms on a terminal; without a terminal, --yes is
/// required.
/// </remarks>
internal static class DeleteCommand
{
    public static string Usage => $"Usage: {AppInfo.CommandName} delete <remote-path>... [-r|--recursive] [--permanent] [-y|--yes]";

    /// <summary>Asks on the terminal, when there is one.</summary>
    public static DeletePrompt TerminalPrompt => new(CanAsk: !Console.IsInputRedirected && !Console.IsErrorRedirected, Ask: ConsolePrompt.ReadLine);

    /// <summary>How to ask for confirmation: whether there is a terminal to ask on, and the question asked there.</summary>
    internal sealed record DeletePrompt(bool CanAsk, Func<string, string> Ask);

    public static async Task<int> RunAsync(
        DriveFiles files,
        IReadOnlyList<string> pathArguments,
        bool recursive,
        bool permanent,
        bool assumeYes,
        DeletePrompt prompt,
        Func<IReadOnlyList<SyncedFolder>> syncedFolders,
        CancellationToken cancellationToken)
    {
        var paths = pathArguments.Select(RemotePath.Parse).ToList();

        // Checked before anything is looked up: wrong paths, then whether there is anyone to ask.
        if (DeleteService.CheckPaths(paths) is { } usage)
        {
            Console.Error.WriteLine(usage.Message);
            return 2;
        }

        if (!assumeYes && !prompt.CanAsk)
        {
            Console.Error.WriteLine("Not asking for confirmation without a terminal: add --yes to delete.");
            return 2;
        }

        var plan = await files.PlanDeletionAsync(pathArguments, recursive, permanent, syncedFolders(), cancellationToken).ConfigureAwait(false);
        if (plan.Problems.Count > 0)
        {
            foreach (var problem in plan.Problems)
            {
                Console.Error.WriteLine(problem.Message);
            }

            if (plan.Problems.Any(p => p.Kind == DeleteProblemKind.FolderNeedsRecursive))
            {
                Console.Error.WriteLine("Nothing deleted. To delete folders with everything in them, add --recursive (-r).");
                return 2;
            }

            if (plan.Problems.Any(p => p.Kind == DeleteProblemKind.Usage))
            {
                return 2;
            }

            Console.Error.WriteLine("Nothing deleted.");
            return 1;
        }

        Console.Error.WriteLine(permanent ? "Permanently delete:" : "Move to the Proton Drive trash:");
        foreach (var item in plan.Items)
        {
            var shown = TerminalOutput.Name(item.Path);
            Console.Error.WriteLine(item.IsFolder ? $"  {shown}/ (folder, with everything in it)" : $"  {shown}");
        }

        foreach (var note in plan.SyncNotes)
        {
            Console.Error.WriteLine(note);
        }

        if (permanent)
        {
            Console.Error.WriteLine("This cannot be undone.");
        }

        if (!assumeYes)
        {
            var answer = prompt.Ask(permanent ? "Delete permanently? [y/N] " : "Move to trash? [y/N] ").Trim();
            if (!answer.Equals("y", StringComparison.OrdinalIgnoreCase) && !answer.Equals("yes", StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("Nothing deleted.");
                return 1;
            }
        }

        var results = (await files.DeleteAsync(plan, cancellationToken).ConfigureAwait(false)).Items;

        foreach (var failed in results.Where(r => !r.Deleted))
        {
            var what = failed.FailedAt == DeleteStep.Delete ? "delete" : "move to trash";
            Console.Error.WriteLine($"Could not {what} {failed.Path}: {failed.Error}");
        }

        foreach (var done in results.Where(r => r.Deleted))
        {
            var shown = TerminalOutput.OutputName(done.Path);
            Console.WriteLine(permanent ? $"Deleted {shown}" : $"Moved {shown} to the trash");
        }

        var failures = results.Count(r => !r.Deleted);
        if (failures > 0)
        {
            Console.Error.WriteLine($"{failures} of {results.Count} could not be deleted.");
            return 1;
        }

        return 0;
    }
}
