using NSkyLabs.ProtonDrive.Cli.Drive;
using NSkyLabs.ProtonDrive.Cli.Mcp;
using NSkyLabs.ProtonDrive.Core.Drive;

namespace NSkyLabs.ProtonDrive.Sync.Tests;

[Collection(ConsoleCollection.Name)]
public sealed class DeleteServiceTests
{
    private readonly FakeDrive _drive = new();

    public DeleteServiceTests()
    {
        // /Docs/a.txt, /Docs/b.txt, /Docs/Sub/inner.txt, /top.txt
        _drive.Folder("/Docs");
        _drive.File("/Docs/a.txt");
        _drive.File("/Docs/b.txt");
        _drive.Folder("/Docs/Sub");
        _drive.File("/Docs/Sub/inner.txt");
        _drive.File("/top.txt");
    }

    private DeleteService Service => new(_drive);

    // ---- Checks before anything changes ----

    [Fact]
    public async Task Files_can_be_deleted_and_the_same_path_given_twice_counts_once()
    {
        var plan = await Plan(["/Docs/a.txt", "Docs/a.txt", "/top.txt"]);

        Assert.True(plan.CanDelete);
        Assert.Equal(["/Docs/a.txt", "/top.txt"], plan.Items.Select(i => i.Path.ToString()));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/Docs/..")]
    public async Task The_root_of_my_files_is_never_deleted(string path)
    {
        var plan = await Plan(["/top.txt", path], recursive: true);

        Assert.Equal(new DeleteProblem(DeleteProblemKind.Usage, "Refusing to delete the root of My files."), Assert.Single(plan.Problems));
        Assert.False(plan.CanDelete);
    }

    [Fact]
    public async Task A_path_inside_another_one_given_is_refused()
    {
        var plan = await Plan(["/Docs", "/Docs/Sub/inner.txt"], recursive: true);

        Assert.Equal(DeleteProblemKind.Usage, Assert.Single(plan.Problems).Kind);
        Assert.Contains("/Docs/Sub/inner.txt is inside another path given", plan.Problems[0].Message);
    }

    [Fact]
    public async Task A_name_that_only_starts_like_another_path_is_not_inside_it()
    {
        _drive.File("/Docs2");

        var plan = await Plan(["/Docs", "/Docs2"], recursive: true);

        Assert.True(plan.CanDelete);
    }

    [Fact]
    public async Task Every_missing_path_is_reported_and_nothing_is_deleted()
    {
        var plan = await Plan(["/Docs/a.txt", "/Docs/missing", "/nowhere/x"]);

        Assert.Equal(2, plan.Problems.Count);
        Assert.All(plan.Problems, p => Assert.Equal(DeleteProblemKind.NotFound, p.Kind));
        Assert.False(plan.CanDelete);
        Assert.Empty(_drive.TrashCalls);
    }

    [Fact]
    public async Task Folders_need_recursive()
    {
        _drive.Folder("/Other");

        var plan = await Plan(["/Docs/Sub", "/Docs/a.txt", "/Other"]);

        Assert.Equal(
            [new DeleteProblem(DeleteProblemKind.FolderNeedsRecursive, "/Docs/Sub is a folder."), new DeleteProblem(DeleteProblemKind.FolderNeedsRecursive, "/Other is a folder.")],
            plan.Problems);
    }

    [Fact]
    public async Task With_recursive_folders_can_be_deleted()
    {
        var plan = await Plan(["/Docs/Sub"], recursive: true);

        Assert.True(plan.CanDelete);
        Assert.True(Assert.Single(plan.Items).IsFolder);
    }

    [Fact]
    public async Task A_plan_with_problems_cannot_be_carried_out()
    {
        var plan = await Plan(["/Docs"]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Service.ExecuteAsync(plan, CancellationToken.None));
        Assert.Empty(_drive.TrashCalls);
    }

    // ---- Trash and permanent deletion ----

    [Fact]
    public async Task By_default_items_go_to_the_trash_and_are_not_deleted_for_good()
    {
        var a = _drive.Uid("/Docs/a.txt");
        var sub = _drive.Uid("/Docs/Sub");

        var results = await Execute(["/Docs/a.txt", "/Docs/Sub"], recursive: true);

        Assert.All(results, r => Assert.True(r.Done));
        Assert.True(_drive.IsTrashed(a));
        Assert.True(_drive.IsTrashed(sub));
        Assert.Equal([a, sub], Assert.Single(_drive.TrashCalls));
        Assert.Empty(_drive.DeleteCalls);
    }

    [Fact]
    public async Task Permanent_deletion_moves_to_the_trash_first_then_deletes()
    {
        var a = _drive.Uid("/Docs/a.txt");

        var results = await Execute(["/Docs/a.txt"], permanent: true);

        Assert.True(Assert.Single(results).Done);
        Assert.Single(_drive.TrashCalls);
        Assert.Equal([a], Assert.Single(_drive.DeleteCalls));
        Assert.True(_drive.IsGone(a));
    }

    [Fact]
    public async Task An_item_that_could_not_be_trashed_is_not_deleted_for_good()
    {
        var a = _drive.Uid("/Docs/a.txt");
        var b = _drive.Uid("/Docs/b.txt");
        _drive.FailTrashUids.Add(a);

        var results = await Execute(["/Docs/a.txt", "/Docs/b.txt"], permanent: true);

        var failed = results.Single(r => !r.Done);
        Assert.Equal((a, DeleteStep.Trash, "trash refused"), (failed.Item.Node.Uid, failed.FailedAt!.Value, failed.Error));
        Assert.Equal([b], Assert.Single(_drive.DeleteCalls));
        Assert.True(_drive.Exists("/Docs/a.txt"));
        Assert.True(_drive.IsGone(b));
    }

    [Fact]
    public async Task A_failed_permanent_deletion_leaves_the_item_in_the_trash()
    {
        var a = _drive.Uid("/Docs/a.txt");
        _drive.FailDeleteUids.Add(a);

        var results = await Execute(["/Docs/a.txt"], permanent: true);

        var result = Assert.Single(results);
        Assert.Equal(DeleteStep.Delete, result.FailedAt);
        Assert.True(_drive.IsTrashed(a));
    }

    [Fact]
    public async Task An_item_without_a_result_counts_as_failed_and_is_not_deleted_for_good()
    {
        var a = _drive.Uid("/Docs/a.txt");
        _drive.SkipTrashResultUids.Add(a);

        var results = await Execute(["/Docs/a.txt", "/Docs/b.txt"], permanent: true);

        Assert.Contains("did not report", results.Single(r => r.Item.Node.Uid == a).Error);
        Assert.DoesNotContain(a, Assert.Single(_drive.DeleteCalls));
    }

    [Fact]
    public async Task Results_are_in_the_order_of_the_plan()
    {
        var results = await Execute(["/top.txt", "/Docs/a.txt", "/Docs/b.txt"]);

        Assert.Equal(["/top.txt", "/Docs/a.txt", "/Docs/b.txt"], results.Select(r => r.Item.Path.ToString()));
    }

    // ---- Notes about synced folders ----

    [Fact]
    public async Task Notes_say_what_happens_to_synced_folders()
    {
        var pair = new SyncPair { Id = "p", LocalPath = "/home/me/Docs", RemotePath = "/Docs", RemoteRootUid = _drive.Uid("/Docs").ToString() };

        var inside = DeleteService.GetSyncNotes(await Plan(["/Docs/Sub/inner.txt"]), [pair]).ToList();
        var root = DeleteService.GetSyncNotes(await Plan(["/Docs"], recursive: true), [pair]).ToList();
        var outside = DeleteService.GetSyncNotes(await Plan(["/top.txt"]), [pair]).ToList();

        Assert.Equal(["Note: /Docs/Sub/inner.txt is inside a folder synced with /home/me/Docs. The next sync moves the local copy to that folder's local trash (.protondrive/trash)."], inside);
        Assert.Equal(["Note: /Docs is synced with /home/me/Docs. Syncing that folder will stop until the remote folder is restored or the pair is removed; local files are not touched."], root);
        Assert.Empty(outside);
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
        var pair = new SyncPair { Id = "p", LocalPath = "/home/me/Docs", RemotePath = "/Docs", RemoteRootUid = _drive.Uid("/Docs").ToString() };

        var (_, output) = await CommandCapture.RunAsync(
            () => DeleteCommand.RunAsync(Service, ["/Docs/a.txt"], false, false, false, Answer("n"), () => [pair], CancellationToken.None),
            CancellationToken.None);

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

    private Task<DeletePlan> Plan(string[] paths, bool recursive = false, bool permanent = false) =>
        Service.PlanAsync(paths.Select(RemotePath.Parse).ToList(), recursive, permanent, CancellationToken.None);

    private async Task<IReadOnlyList<DeleteItemResult>> Execute(string[] paths, bool recursive = false, bool permanent = false)
    {
        var plan = await Plan(paths, recursive, permanent);
        Assert.Empty(plan.Problems);
        return await Service.ExecuteAsync(plan, CancellationToken.None);
    }

    private Task<(int ExitCode, string Output)> Command(
        string[] paths,
        bool recursive = false,
        bool permanent = false,
        bool assumeYes = false,
        DeleteCommand.DeletePrompt? prompt = null) =>
        CommandCapture.RunAsync(
            () => DeleteCommand.RunAsync(Service, paths, recursive, permanent, assumeYes, prompt ?? Answer("y"), () => [], CancellationToken.None),
            CancellationToken.None);
}
