using NSkyLabs.ProtonDrive.Cli.Drive;
using NSkyLabs.ProtonDrive.Tests;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

[Collection(ConsoleCollection.Name)]
public sealed class MoveCommandTests
{
    private readonly FakeDrive _drive = new();

    public MoveCommandTests()
    {
        // /Docs/a.txt, /Docs/b.txt, /Docs/Sub/, /Archive/old.txt, /Archive/Docs (a file), /top.txt
        _drive.Folder("/Docs");
        _drive.File("/Docs/a.txt");
        _drive.File("/Docs/b.txt");
        _drive.Folder("/Docs/Sub");
        _drive.Folder("/Archive");
        _drive.File("/Archive/old.txt");
        _drive.File("/top.txt");
    }

    // ---- The command: messages and exit codes ----

    [Fact]
    public async Task The_command_prints_each_move_and_exits_0()
    {
        var (exitCode, output) = await Command(["/Docs/a.txt", "/Archive"], MoveMode.Move);

        Assert.Equal(0, exitCode);
        Assert.Equal("Moved /Docs/a.txt -> /Archive/a.txt", output);
    }

    [Fact]
    public async Task The_command_lists_the_problems_and_says_nothing_was_moved()
    {
        _drive.File("/Archive/a.txt");

        var (exitCode, output) = await Command(["/Docs/a.txt", "/Docs/missing", "/Archive"], MoveMode.Move);

        Assert.Equal(1, exitCode);
        Assert.EndsWith("Nothing was moved.", output);
        Assert.Contains("'missing' not found", output);
    }

    [Fact]
    public async Task Moving_the_root_is_a_usage_error()
    {
        var (exitCode, output) = await Command(["/", "/Archive"], MoveMode.Move);

        Assert.Equal(2, exitCode);
        Assert.Equal("The root of My files cannot be moved.", output);
    }

    [Fact]
    public async Task The_command_reports_partial_failures_with_exit_code_1()
    {
        _drive.FailUids.Add(_drive.Uid("/Docs/b.txt"));

        var (exitCode, output) = await Command(["/Docs/a.txt", "/Docs/b.txt", "/Archive"], MoveMode.Move);

        Assert.Equal(1, exitCode);
        Assert.Contains("Moved /Docs/a.txt -> /Archive/a.txt", output);
        Assert.Contains("Could not move /Docs/b.txt to /Archive/b.txt: server said no", output);
        Assert.EndsWith("1 of 2 could not be moved.", output);
    }

    [Fact]
    public async Task Rename_mode_uses_its_own_words()
    {
        var (exitCode, output) = await Command(["/Docs/a.txt", "/Docs/c.txt"], MoveMode.Rename);

        Assert.Equal(0, exitCode);
        Assert.Equal("Renamed /Docs/a.txt -> /Docs/c.txt", output);

        _drive.File("/Docs/d.txt");
        (exitCode, output) = await Command(["/Docs/c.txt", "/Docs/d.txt"], MoveMode.Rename);
        Assert.Equal(1, exitCode);
        Assert.EndsWith("Nothing was renamed.", output);
    }

    [Fact]
    public async Task The_command_prints_each_item_then_the_sync_notes()
    {
        _drive.Folder("/Synced");
        var pair = Pair("/Synced", "/home/me/Synced");

        var (_, output) = await Command(["/Docs/a.txt", "/Synced"], MoveMode.Move, [pair]);

        var lines = output.Split(Environment.NewLine);
        Assert.Equal("Moved /Docs/a.txt -> /Synced/a.txt", lines[0]);
        Assert.StartsWith("Note: /Docs/a.txt moves into the folder synced", lines[1]);
    }

    // ---- Helpers ----

    private Task<(int ExitCode, string Output)> Command(string[] arguments, MoveMode mode, IReadOnlyList<SyncedFolder>? synced = null) =>
        ConsoleCapture.RunAsync(() => mode == MoveMode.Rename
            ? RenameCommand.RunAsync(new DriveFiles(_drive), arguments[0], RemotePath.Parse(arguments[1]).Segments[^1], () => synced ?? [], CancellationToken.None)
            : MoveCommand.RunAsync(new DriveFiles(_drive), arguments, () => synced ?? [], CancellationToken.None));

    private SyncedFolder Pair(string remotePath, string localPath) => new(localPath, _drive.Uid(remotePath).ToString());
}
