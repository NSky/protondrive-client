namespace NSkyLabs.ProtonDrive.Cli.Drive;

/// <summary>
/// <c>mkdir &lt;remote-path&gt;... [-p]</c>: creates folders on Proton Drive, like <c>mkdir</c>. The rules are in the
/// library (<see cref="DriveFiles.CreateFoldersAsync"/>); this prints each folder created and each failure.
/// </summary>
internal static class MkdirCommand
{
    public static string Usage => $"Usage: {AppInfo.CommandName} mkdir <remote-path>... [-p|--parents]";

    public static async Task<int> RunAsync(DriveFiles files, IReadOnlyList<string> arguments, bool parents, CancellationToken cancellationToken)
    {
        if (arguments.Any(a => RemotePath.Parse(a).IsRoot))
        {
            Console.Error.WriteLine("The root of My files already exists.");
            return 1;
        }

        void Show(FolderCreation result)
        {
            foreach (var created in result.Created)
            {
                Console.WriteLine($"Created {created}");
            }

            if (result.Problem is { } problem)
            {
                Console.Error.WriteLine(Describe(problem));
            }
        }

        var results = await files.CreateFoldersAsync(arguments, parents, Show, cancellationToken).ConfigureAwait(false);

        var failed = results.Count(r => !r.Succeeded);
        if (failed > 0)
        {
            Console.Error.WriteLine($"{failed} of {results.Count} folder(s) could not be created.");
            return 1;
        }

        return 0;
    }

    /// <summary>The problem in the CLI's words: a missing parent says which option creates it.</summary>
    internal static string Describe(MkdirProblem problem) => problem.Kind switch
    {
        MkdirProblemKind.ParentMissing => $"{problem.Path} does not exist. Use --parents (-p) to create missing parent folders.",
        _ => problem.Message,
    };
}
