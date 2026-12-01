using System.Text;
using ModelContextProtocol.Protocol;
using NSkyLabs.ProtonDrive.Cli.Drive;

namespace NSkyLabs.ProtonDrive.Cli.Mcp;

/// <summary>
/// The MCP tools: each one maps the client's paths into the server's scope (<see cref="McpPaths"/>), calls the library
/// and words the result for the client, naming the tools' own parameters rather than command-line options.
/// </summary>
/// <remarks>
/// Tools that change something take <see cref="_changes"/> first, so they run one at a time: two moves planned at once
/// could both find a name free. Tools that only read run side by side.
/// </remarks>
internal sealed class McpTools(McpDrive drive, McpOptions options, McpPaths scope)
{
    internal const int MaxConflictsShown = UploadCommand.MaxConflictsShown;

    private readonly SemaphoreSlim _changes = new(1, 1);

    public Task<CallToolResult> ListFolderAsync(string? path, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var remote = scope.Remote(path);
        var items = await drive.Files.ListAsync(remote, cancellationToken).ConfigureAwait(false);
        return items.Count == 0 ? Ok($"{remote}: empty folder") : Ok(string.Join('\n', ListCommand.Lines(items, name => name)));
    });

    public Task<CallToolResult> GetInfoAsync(string[] paths, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        if (drive.Info is null)
        {
            return Error("get_info is not available.");
        }

        var output = new StringWriter(new StringBuilder());
        var exitCode = await drive.Info(paths.Select(scope.Remote).ToList(), output, cancellationToken).ConfigureAwait(false);
        return Result(exitCode == 0, output.ToString().TrimEnd());
    });

    public Task<CallToolResult> ReadTextFileAsync(string path, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var remote = scope.Remote(path);
        var read = await drive.Files.ReadTextAsync(remote, options.MaxReadBytes, cancellationToken).ConfigureAwait(false);

        // On success, the file's text exactly.
        return read.Ok ? Ok(read.Text) : Error(McpServerCommand.DescribeReadFailure(remote, read, options.MaxReadBytes));
    });

    public Task<CallToolResult> DownloadAsync(string path, string? localFolder, CancellationToken cancellationToken) => ChangeAsync(async () =>
    {
        var remote = scope.Remote(path);
        var local = scope.Local(localFolder ?? ".");
        var outcome = await drive.Files.DownloadAsync(remote, local, null, cancellationToken).ConfigureAwait(false);
        return Transferred(outcome, "Downloaded", local);
    }, cancellationToken);

    public Task<CallToolResult> UploadAsync(string localPath, string? remoteFolder, CancellationToken cancellationToken) => ChangeAsync(async () =>
    {
        var local = scope.Local(localPath);
        var remote = scope.Remote(remoteFolder);
        var outcome = await drive.Files.UploadAsync(local, remote, null, cancellationToken).ConfigureAwait(false);

        if (outcome.Conflicts.Count > 0)
        {
            var lines = new List<string> { $"{outcome.Conflicts.Count} item(s) already exist on Proton Drive:" };
            lines.AddRange(outcome.Conflicts.Take(MaxConflictsShown).Select(c => $"  {c}"));
            if (outcome.Conflicts.Count > MaxConflictsShown)
            {
                lines.Add($"  ... and {outcome.Conflicts.Count - MaxConflictsShown} more");
            }

            lines.Add("Nothing was uploaded.");
            return Error(lines);
        }

        return outcome.StoppedBecause is { } reason ? Error(reason) : Transferred(outcome, "Uploaded", remote);
    }, cancellationToken);

    public Task<CallToolResult> CreateFolderAsync(string[] paths, bool parents, CancellationToken cancellationToken) => ChangeAsync(async () =>
    {
        var results = await drive.Files.CreateFoldersAsync(paths.Select(scope.RemoteItem), parents, null, cancellationToken).ConfigureAwait(false);

        var lines = new List<string>();
        foreach (var result in results)
        {
            lines.AddRange(result.Created.Select(c => $"Created {c}"));
            if (result.Problem is { } problem)
            {
                lines.Add(problem.Kind switch
                {
                    MkdirProblemKind.ParentMissing => $"{problem.Path} does not exist. Set parents to true to create missing parent folders.",
                    MkdirProblemKind.AlreadyExists => $"{problem.Path} already exists. Set parents to true to accept existing folders.",
                    _ => problem.Message,
                });
            }
        }

        if (lines.Count == 0)
        {
            lines.Add("The folders already exist.");
        }

        return Result(results.All(r => r.Succeeded), lines);
    }, cancellationToken);

    public Task<CallToolResult> MoveAsync(string[] sources, string destination, CancellationToken cancellationToken) => ChangeAsync(async () =>
    {
        var items = sources.Select(scope.RemoteItem).ToList();
        var target = scope.Remote(destination);
        var result = await drive.Files.MoveAsync(items, target, drive.SyncedFolders(), null, cancellationToken).ConfigureAwait(false);
        return Moved(result, "move", "moved");
    }, cancellationToken);

    public Task<CallToolResult> RenameAsync(string path, string newName, CancellationToken cancellationToken) => ChangeAsync(async () =>
    {
        var item = scope.RemoteItem(path);
        if (RenameRules.Check(newName) is NameProblem.ContainsSlash)
        {
            return Error("The new name cannot contain '/'. To move an item to another folder, use the move tool.");
        }

        var result = await drive.Files.RenameAsync(item, newName, drive.SyncedFolders(), null, cancellationToken).ConfigureAwait(false);
        return Moved(result, "rename", "renamed");
    }, cancellationToken);

    public Task<CallToolResult> TrashAsync(string[] paths, bool recursive, CancellationToken cancellationToken) => ChangeAsync(async () =>
    {
        var items = paths.Select(scope.RemoteItem).ToList();
        var result = await drive.Files.TrashAsync(items, recursive, drive.SyncedFolders(), cancellationToken).ConfigureAwait(false);

        if (result.Problems.Count > 0)
        {
            var lines = result.Problems.Select(p => p.Message).ToList();
            lines.Add(result.Problems.Any(p => p.Kind == DeleteProblemKind.FolderNeedsRecursive)
                ? "Nothing was moved to the trash. To trash folders with everything in them, set recursive to true."
                : "Nothing was moved to the trash.");
            return Error(lines);
        }

        var output = new List<string>();
        output.AddRange(result.Items.Where(i => i.Deleted).Select(i => $"Moved {i.Path} to the trash"));
        output.AddRange(result.Items.Where(i => !i.Deleted).Select(i => $"Could not move {i.Path} to the trash: {i.Error}"));
        output.AddRange(result.SyncNotes);
        return Result(result.Succeeded, output);
    }, cancellationToken);

    private static CallToolResult Moved(MoveResult result, string verb, string past)
    {
        if (result.Problems.Count > 0)
        {
            return Error([.. result.Problems.Select(p => p.Message), $"Nothing was {past}."]);
        }

        var lines = new List<string>();
        foreach (var item in result.Items)
        {
            lines.Add(item.Moved
                ? $"{char.ToUpperInvariant(past[0])}{past[1..]} {item.Source} -> {item.Target}"
                : $"Could not {verb} {item.Source} to {item.Target}: {item.Error}");
        }

        lines.AddRange(result.SyncNotes);
        return Result(result.Succeeded, lines);
    }

    private static CallToolResult Transferred(TransferOutcome outcome, string verb, string destination)
    {
        var lines = new List<string>();
        lines.AddRange(outcome.Skipped.Select(s => $"Skipped {s}"));
        lines.AddRange(outcome.Files.Where(f => !f.Succeeded).Select(f => $"Failed {f.RemotePath}: {f.Failure!.Message}"));

        var failed = outcome.Files.Count(f => !f.Succeeded);
        var bytes = outcome.Files.Where(f => f.Succeeded).Sum(f => f.Size);
        var summary = $"{verb} {outcome.Files.Count - failed} of {outcome.Files.Count} file(s), {bytes:N0} bytes, to {destination}";
        if (failed > 0)
        {
            summary += $"; {failed} failed";
        }

        lines.Add(summary + ".");
        return Result(outcome.Succeeded, lines);
    }

    /// <summary>Runs a tool that changes something, after any other such tool has finished.</summary>
    private async Task<CallToolResult> ChangeAsync(Func<Task<CallToolResult>> tool, CancellationToken cancellationToken)
    {
        await _changes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RunAsync(tool).ConfigureAwait(false);
        }
        finally
        {
            _changes.Release();
        }
    }

    /// <summary>Turns a failure into an error result the client shows; cancellation is left to the server.</summary>
    private static async Task<CallToolResult> RunAsync(Func<Task<CallToolResult>> tool)
    {
        try
        {
            return await tool().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error(McpServerCommand.DescribeError(ex));
        }
    }

    private static CallToolResult Ok(string text) => Result(true, text);

    private static CallToolResult Error(string text) => Result(false, text);

    private static CallToolResult Error(IEnumerable<string> lines) => Result(false, lines);

    private static CallToolResult Result(bool ok, IEnumerable<string> lines) => Result(ok, string.Join('\n', lines));

    private static CallToolResult Result(bool ok, string text) =>
        new() { Content = [new TextContentBlock { Text = text.Length > 0 ? text : ok ? "Done." : "Failed." }], IsError = !ok };
}
