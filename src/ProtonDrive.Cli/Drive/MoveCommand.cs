using NSkyLabs.ProtonDrive.Sync;

namespace NSkyLabs.ProtonDrive.Cli.Drive;

/// <summary>
/// <c>move &lt;source&gt;... &lt;destination&gt;</c>: moves or renames files and folders on Proton Drive, like <c>mv</c>.
/// The rules and checks are in <see cref="MoveService"/>; this prints its plan and results.
/// </summary>
internal static class MoveCommand
{
    public static string Usage => $"Usage: {AppInfo.CommandName} move <source>... <destination>";

    public static Task<int> RunAsync(AuthenticatedContext context, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        return RunAsync(context, arguments, MoveMode.Move, cancellationToken);
    }

    public static Task<int> RunAsync(AuthenticatedContext context, IReadOnlyList<string> arguments, MoveMode mode, CancellationToken cancellationToken)
    {
        var service = new MoveService(new SdkDrive(DriveBrowser.Create(context)));
        return RunAsync(service, arguments, mode, () => LoadSyncedFolders(context.Options), cancellationToken);
    }

    /// <summary>The command with its Proton Drive and sync settings given, so tests can run it on an in-memory tree.</summary>
    internal static async Task<int> RunAsync(
        MoveService service,
        IReadOnlyList<string> arguments,
        MoveMode mode,
        Func<IReadOnlyList<SyncedFolder>> syncedFolders,
        CancellationToken cancellationToken)
    {
        var sources = arguments.Take(arguments.Count - 1).Select(RemotePath.Parse).ToList();
        var destination = RemotePath.Parse(arguments[^1]);

        var plan = await service.PlanAsync(sources, destination, mode, cancellationToken).ConfigureAwait(false);
        if (plan.Problems.Count > 0)
        {
            foreach (var problem in plan.Problems)
            {
                Console.Error.WriteLine(problem.Message);
            }

            if (plan.Problems.Any(p => p.Kind == MoveProblemKind.Usage))
            {
                return 2;
            }

            Console.Error.WriteLine($"Nothing was {mode.Past}.");
            return 1;
        }

        foreach (var note in MoveService.GetSyncNotes(plan, syncedFolders()))
        {
            Console.Error.WriteLine(note);
        }

        void Show(MoveItemResult result)
        {
            if (result.Moved)
            {
                Console.WriteLine($"{mode.PastCapitalized} {result.Item.Source} -> {result.Item.Target}");
            }
            else
            {
                Console.Error.WriteLine($"Could not {mode.Verb} {result.Item.Source} to {result.Item.Target}: {result.Error}");
            }
        }

        var results = await service.ExecuteAsync(plan, Show, cancellationToken).ConfigureAwait(false);

        var failed = results.Count(r => !r.Moved);
        if (failed > 0)
        {
            Console.Error.WriteLine($"{failed} of {results.Count} could not be {mode.Past}.");
            return 1;
        }

        return 0;
    }

    /// <summary>The synced folders, for the notes; none when the settings cannot be read (the move does not depend on them).</summary>
    private static IReadOnlyList<SyncedFolder> LoadSyncedFolders(ProtonDriveOptions options)
    {
        try
        {
            return [.. new SyncPairStore(options).Load().Select(p => p.ToSyncedFolder())];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or TimeoutException)
        {
            return [];
        }
    }
}
