using NSkyLabs.ProtonDrive.Cli.Drive;
using NSkyLabs.ProtonDrive.Tests;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

[Collection(ConsoleCollection.Name)]
public sealed class DeleteCommandTests
{
    private readonly FakeDrive _drive = new();

    public DeleteCommandTests()
    {
        // /Docs/a.txt, /Docs/b.txt, /Docs/Sub/inner.txt, /top.txt
        _drive.Folder("/Docs");
        _drive.File("/Docs/a.txt");
        _drive.File("/Docs/b.txt");
        _drive.Folder("/Docs/Sub");
        _drive.File("/Docs/Sub/inner.txt");
        _drive.File("/top.txt");
    }

    // ---- The command: confirmation, messages and exit codes ----

    [Fact]
    public async Task Without_a_terminal_and_without_yes_nothing_is_looked_up()
    {
        var (exitCode, output) = await Command(["/Docs/missing"], prompt: NoTerminal);

        Assert.Equal(2, exitCode);
        Assert.Equal("Not asking for confirmation without a terminal: add --yes to delete.", output);
        Assert.Empty(_drive.TrashCalls);
    }

    [Fact]
    public async Task Path_errors_come_before_the_terminal_check()
    {
        Assert.Equal((2, "Refusing to delete the root of My files."), await Command(["/"], prompt: NoTerminal));
        Assert.Equal(2, (await Command(["/Docs", "/Docs/a.txt"], prompt: NoTerminal)).ExitCode);
    }

    [Fact]
    public async Task The_items_are_listed_and_deleted_after_yes()
    {
        string? asked = null;
        var (exitCode, output) = await Command(["/Docs/a.txt", "/Docs/Sub"], recursive: true, prompt: Answer("y", q => asked = q));

        Assert.Equal(0, exitCode);
        Assert.Equal("Move to trash? [y/N] ", asked);
        Assert.Equal(
            """
            Move to the Proton Drive trash:
              /Docs/a.txt
              /Docs/Sub/ (folder, with everything in it)
            Moved /Docs/a.txt to the trash
            Moved /Docs/Sub to the trash
            """.ReplaceLineEndings(),
            output);
        Assert.False(_drive.Exists("/Docs/a.txt"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("n")]
    [InlineData("no")]
    [InlineData("maybe")]
    public async Task Anything_but_yes_deletes_nothing(string answer)
    {
        var (exitCode, output) = await Command(["/Docs/a.txt"], prompt: Answer(answer));

        Assert.Equal(1, exitCode);
        Assert.EndsWith("Nothing deleted.", output);
        Assert.Empty(_drive.TrashCalls);
    }

    [Theory]
    [InlineData("Y")]
    [InlineData(" yes ")]
    public async Task Yes_is_accepted_in_any_case(string answer)
    {
        Assert.Equal(0, (await Command(["/Docs/a.txt"], prompt: Answer(answer))).ExitCode);
    }

    [Fact]
    public async Task With_yes_the_command_does_not_ask()
    {
        var (exitCode, _) = await Command(["/Docs/a.txt"], assumeYes: true, prompt: new DeleteCommand.DeletePrompt(true, _ => throw new InvalidOperationException("asked")));

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task Permanent_deletion_warns_and_asks_its_own_question()
    {
        string? asked = null;
        var (exitCode, output) = await Command(["/Docs/a.txt"], permanent: true, prompt: Answer("y", q => asked = q));

        Assert.Equal(0, exitCode);
        Assert.Equal("Delete permanently? [y/N] ", asked);
        Assert.StartsWith("Permanently delete:", output);
        Assert.Contains("This cannot be undone.", output);
        Assert.EndsWith("Deleted /Docs/a.txt", output);
    }

    [Fact]
    public async Task A_folder_without_recursive_is_exit_code_2_with_a_hint()
    {
        var (exitCode, output) = await Command(["/Docs"], assumeYes: true);

        Assert.Equal(2, exitCode);
        Assert.Equal("/Docs is a folder." + Environment.NewLine + "Nothing deleted. To delete folders with everything in them, add --recursive (-r).", output);
    }

    [Fact]
    public async Task A_missing_path_is_exit_code_1()
    {
        var (exitCode, output) = await Command(["/Docs/missing"], assumeYes: true);

        Assert.Equal(1, exitCode);
        Assert.Equal("/Docs/missing: 'missing' not found" + Environment.NewLine + "Nothing deleted.", output);
    }

    [Fact]
    public async Task Partial_failures_are_reported_with_exit_code_1()
    {
        _drive.FailTrashUids.Add(_drive.Uid("/Docs/b.txt"));

        var (exitCode, output) = await Command(["/Docs/a.txt", "/Docs/b.txt"], assumeYes: true);

        Assert.Equal(1, exitCode);
        Assert.Contains("Could not move to trash /Docs/b.txt: trash refused", output);
        Assert.Contains("Moved /Docs/a.txt to the trash", output);
        Assert.EndsWith("1 of 2 could not be deleted.", output);
    }

    [Fact]
    public async Task Sync_notes_are_shown_before_asking()
    {
        var pair = new SyncedFolder("/home/me/Docs", _drive.Uid("/Docs").ToString());

        var (_, output) = await Command(["/Docs/a.txt"], prompt: Answer("n"), synced: [pair]);

        Assert.Contains("Note: /Docs/a.txt is inside a folder synced with /home/me/Docs.", output);
        Assert.EndsWith("Nothing deleted.", output);
    }

    // ---- Helpers ----

    private static readonly DeleteCommand.DeletePrompt NoTerminal = new(CanAsk: false, _ => throw new InvalidOperationException("asked"));

    private static DeleteCommand.DeletePrompt Answer(string answer, Action<string>? seen = null) =>
        new(CanAsk: true, question =>
        {
            seen?.Invoke(question);
            return answer;
        });

    private Task<(int ExitCode, string Output)> Command(
        string[] paths,
        bool recursive = false,
        bool permanent = false,
        bool assumeYes = false,
        DeleteCommand.DeletePrompt? prompt = null,
        IReadOnlyList<SyncedFolder>? synced = null) =>
        ConsoleCapture.RunAsync(() => DeleteCommand.RunAsync(
            new DriveFiles(_drive), paths, recursive, permanent, assumeYes, prompt ?? Answer("y"), () => synced ?? [], CancellationToken.None));
}
