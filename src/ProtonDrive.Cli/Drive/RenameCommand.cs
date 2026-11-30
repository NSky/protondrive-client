namespace NSkyLabs.ProtonDrive.Cli.Drive;

/// <summary>
/// <c>rename &lt;path&gt; &lt;new-name&gt;</c>: gives a file or folder a new name in the same folder.
/// </summary>
/// <remarks>
/// Proton Drive renames by moving the item within its folder under the new name, as the sync does. This runs
/// <see cref="MoveCommand"/> in rename mode, so the same checks apply: nothing is ever overwritten, and a name that
/// is taken (also by a folder) is refused rather than moving the item into that folder.
/// </remarks>
internal static class RenameCommand
{
    public static string Usage => $"Usage: {AppInfo.CommandName} rename <path> <new-name>";

    public static Task<int> RunAsync(AuthenticatedContext context, string pathArgument, string newName, CancellationToken cancellationToken)
    {
        if (CheckName(newName) is { } problem)
        {
            Console.Error.WriteLine(problem);
            return Task.FromResult(2);
        }

        var path = RemotePath.Parse(pathArgument);
        if (path.IsRoot)
        {
            Console.Error.WriteLine("The root of My files cannot be renamed.");
            return Task.FromResult(2);
        }

        return MoveCommand.RunAsync(context, [path.ToString(), NewPath(path, newName).ToString()], MoveCommand.Mode.Rename, cancellationToken);
    }

    /// <summary>Why <paramref name="name"/> cannot be a new name, or null when it can.</summary>
    internal static string? CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "The new name is empty.";
        }

        if (name.Contains('/'))
        {
            return $"The new name cannot contain '/'. To move an item to another folder, use '{AppInfo.CommandName} move'.";
        }

        if (name is "." or "..")
        {
            return $"'{name}' cannot be used as a name.";
        }

        if (name.Any(char.IsControl))
        {
            return "The new name cannot contain control characters (such as a line break or tab).";
        }

        return null;
    }

    /// <summary>The path of <paramref name="path"/> after renaming it to <paramref name="newName"/>.</summary>
    internal static RemotePath NewPath(RemotePath path, string newName)
    {
        return RemotePath.Parse(string.Join('/', path.Segments.Take(path.Segments.Count - 1).Append(newName)));
    }
}
