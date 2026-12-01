namespace NSkyLabs.ProtonDrive.Cli.Drive;

/// <summary>
/// <c>move &lt;source&gt;... &lt;destination&gt;</c>: moves or renames files and folders on Proton Drive, like <c>mv</c>.
/// The rules and checks are in the library (<see cref="DriveFiles.MoveAsync"/>); this prints the results.
/// </summary>
internal static class MoveCommand
{
    public static string Usage => $"Usage: {AppInfo.CommandName} move <source>... <destination>";

    public static Task<int> RunAsync(DriveFiles files, IReadOnlyList<string> arguments, Func<IReadOnlyList<SyncedFolder>> syncedFolders, CancellationToken cancellationToken)
    {
        return ReportAsync(
            MoveMode.Move,
            onMoved => files.MoveAsync(arguments.Take(arguments.Count - 1), arguments[^1], syncedFolders(), onMoved, cancellationToken));
    }

    /// <summary>Runs a move or rename and prints each item as it is done, then the sync notes and any failures.</summary>
    internal static async Task<int> ReportAsync(MoveMode mode, Func<Action<MovedItem>, Task<MoveResult>> move)
    {
        var result = await move(item =>
        {
            if (item.Moved)
            {
                Console.WriteLine($"{mode.PastCapitalized} {item.Source} -> {item.Target}");
            }
            else
            {
                Console.Error.WriteLine($"Could not {mode.Verb} {item.Source} to {item.Target}: {item.Error}");
            }
        }).ConfigureAwait(false);

        if (result.Problems.Count > 0)
        {
            foreach (var problem in result.Problems)
            {
                Console.Error.WriteLine(problem.Message);
            }

            if (result.Problems.Any(p => p.Kind == MoveProblemKind.Usage))
            {
                return 2;
            }

            Console.Error.WriteLine($"Nothing was {mode.Past}.");
            return 1;
        }

        foreach (var note in result.SyncNotes)
        {
            Console.Error.WriteLine(note);
        }

        var failed = result.Items.Count(i => !i.Moved);
        if (failed > 0)
        {
            Console.Error.WriteLine($"{failed} of {result.Items.Count} could not be {mode.Past}.");
            return 1;
        }

        return 0;
    }
}
