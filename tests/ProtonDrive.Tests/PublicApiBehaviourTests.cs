using System.Runtime.Versioning;
using NSkyLabs.ProtonDrive.Core;
using NSkyLabs.ProtonDrive.Core.Auth;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;

namespace NSkyLabs.ProtonDrive.Tests;

/// <summary>What another app sees through the public API, run on the in-memory drive and temporary folders.</summary>
[SupportedOSPlatform("linux")]
public sealed class PublicApiBehaviourTests : IDisposable
{
    private static readonly DateTimeOffset Modified = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);

    private readonly FakeDrive _drive = new();
    private readonly string _temp = Directory.CreateTempSubdirectory("protondrive-api-tests-").FullName;
    private readonly DriveFiles _files;

    public PublicApiBehaviourTests()
    {
        // /Docs/, /Docs/b.txt, /Docs/A.txt, /Docs/Sub/, /Docs/Note (a Proton Doc), /top.txt
        _drive.Folder("/Docs");
        _drive.File("/Docs/b.txt", "bee", modified: Modified);
        _drive.File("/Docs/A.txt", "hello");
        _drive.Folder("/Docs/Sub");
        _drive.File("/Docs/Note", "", mediaType: "application/vnd.proton.doc");
        _drive.File("/top.txt", "top");
        _files = new DriveFiles(_drive);
    }

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- Reading ----

    [Fact]
    public async Task A_folder_lists_folders_first_then_by_name_with_its_own_item_type()
    {
        var items = await _files.ListAsync("Docs", Ct);

        Assert.Equal(["Sub", "A.txt", "b.txt", "Note"], items.Select(i => i.Name));
        Assert.Equal([DriveItemKind.Folder, DriveItemKind.File, DriveItemKind.File, DriveItemKind.Document], items.Select(i => i.Kind));
        Assert.Equal("/Docs/Sub", items[0].Path);
        Assert.Null(items[0].Size);

        var b = items.Single(i => i.Name == "b.txt");
        Assert.Equal((3L, Modified, "text/plain"), (b.Size!.Value, b.Modified, b.MediaType!));
        Assert.Equal(_drive.Uid("/Docs/b.txt").ToString(), b.Id);
        Assert.True(b.NameDecrypted);
    }

    [Fact]
    public async Task A_file_lists_as_itself_and_missing_paths_say_so()
    {
        Assert.Equal("/top.txt", Assert.Single(await _files.ListAsync("/top.txt", Ct)).Path);
        Assert.Equal(DriveItemKind.Folder, (await _files.GetItemAsync("/", Ct)).Kind);

        var missing = await Assert.ThrowsAsync<RemotePathNotFoundException>(() => _files.GetItemAsync("/Docs/nope", Ct));
        Assert.Equal("/Docs/nope", missing.Path);
    }

    [Fact]
    public async Task Text_is_read_into_memory_with_a_limit()
    {
        Assert.Equal("hello", (await _files.ReadTextAsync("/Docs/A.txt", 100, Ct)).Text);
        Assert.Equal(TextReadOutcome.TooLarge, (await _files.ReadTextAsync("/Docs/A.txt", 2, Ct)).Outcome);
        Assert.Equal(TextReadOutcome.IsAFolder, (await _files.ReadTextAsync("/Docs", 100, Ct)).Outcome);
        Assert.Equal(TextReadOutcome.NoFileContent, (await _files.ReadTextAsync("/Docs/Note", 100, Ct)).Outcome);
    }

    // ---- Changing ----

    [Fact]
    public async Task Folders_are_created_and_problems_are_data()
    {
        var results = await _files.CreateFoldersAsync(["/New/Deep", "/top.txt"], parents: true, null, Ct);

        Assert.Equal(["/New", "/New/Deep"], results[0].Created);
        Assert.Equal(new MkdirProblem(MkdirProblemKind.IsAFile, "/top.txt"), results[1].Problem);
    }

    [Fact]
    public async Task A_move_reports_each_item_and_what_the_next_sync_does()
    {
        var synced = new SyncedFolder("/home/me/Docs", _drive.Uid("/Docs").ToString());

        var result = await _files.MoveAsync(["/top.txt"], "/Docs/Sub", [synced], null, Ct);

        Assert.True(result.Succeeded);
        Assert.Equal(new MovedItem("/top.txt", "/Docs/Sub/top.txt", null), Assert.Single(result.Items));
        Assert.Contains("moves into the folder synced with /home/me/Docs", Assert.Single(result.SyncNotes));
    }

    [Fact]
    public async Task A_refused_move_changes_nothing()
    {
        var result = await _files.MoveAsync(["/Docs/A.txt", "/top.txt"], "/Docs/Sub", null, null, Ct);
        Assert.True(result.Succeeded);

        // /Docs/Sub/A.txt now exists and is a file: it is never overwritten.
        var taken = await _files.MoveAsync(["/Docs/b.txt"], "/Docs/Sub/A.txt", null, null, Ct);
        Assert.Equal(MoveProblemKind.NotAFolder, Assert.Single(taken.Problems).Kind);
        Assert.Empty(taken.Items);
        Assert.True(_drive.Exists("/Docs/b.txt"));
    }

    [Theory]
    [InlineData("a/b", nameof(MoveProblemKind.InvalidName))]
    [InlineData("", nameof(MoveProblemKind.InvalidName))]
    [InlineData("Sub", nameof(MoveProblemKind.NameTaken))]
    public async Task A_rename_checks_the_name_and_never_moves_into_a_folder(string newName, string kind)
    {
        var result = await _files.RenameAsync("/Docs/A.txt", newName, null, null, Ct);

        Assert.Equal(Enum.Parse<MoveProblemKind>(kind), Assert.Single(result.Problems).Kind);
        Assert.True(_drive.Exists("/Docs/A.txt"));
    }

    [Fact]
    public async Task A_rename_gives_a_new_name_in_the_same_folder()
    {
        var result = await _files.RenameAsync("/Docs/A.txt", "C.txt", null, null, Ct);

        Assert.Equal(new MovedItem("/Docs/A.txt", "/Docs/C.txt", null), Assert.Single(result.Items));
        Assert.Equal(MoveProblemKind.Usage, Assert.Single((await _files.RenameAsync("/", "x", null, null, Ct)).Problems).Kind);
    }

    [Fact]
    public async Task Trash_and_permanent_deletion_report_each_item()
    {
        var trashed = await _files.TrashAsync(["/Docs/A.txt"], recursive: false, null, Ct);
        var deleted = await _files.DeletePermanentlyAsync(["/top.txt"], recursive: false, null, Ct);
        var folder = await _files.TrashAsync(["/Docs/Sub"], recursive: false, null, Ct);

        Assert.True(trashed.Succeeded);
        Assert.Equal(new DeletedItem("/Docs/A.txt", false, null, null), Assert.Single(trashed.Items));
        Assert.False(_drive.Exists("/Docs/A.txt"));
        Assert.True(deleted.Succeeded);
        Assert.Single(_drive.DeleteCalls);
        Assert.Equal(DeleteProblemKind.FolderNeedsRecursive, Assert.Single(folder.Problems).Kind);
    }

    // ---- Transfers ----

    [Fact]
    public async Task An_upload_with_a_taken_name_sends_nothing()
    {
        var local = Path.Join(_temp, "A.txt");
        File.WriteAllText(local, "mine");

        var outcome = await _files.UploadAsync(local, "/Docs", null, Ct);

        Assert.Equal(["/Docs/A.txt (file)"], outcome.Conflicts);
        Assert.Empty(outcome.Files);
        Assert.False(outcome.Succeeded);
        Assert.Empty(_drive.Uploads);
    }

    [Fact]
    public async Task An_upload_reports_each_file_through_the_events()
    {
        var folder = Directory.CreateDirectory(Path.Join(_temp, "Trip")).FullName;
        File.WriteAllText(Path.Join(folder, "a.jpg"), "aa");
        var events = new Events();

        var outcome = await _files.UploadAsync(folder, "/Docs", events, Ct);

        Assert.True(outcome.Succeeded);
        Assert.Equal(1, outcome.FoldersCreated);
        Assert.Equal(new TransferredFile("/Docs/Trip/a.jpg", Path.Join(folder, "a.jpg"), 2, null), Assert.Single(outcome.Files));
        Assert.Equal(["planned /Docs 1 2", "folders 1", "started /Docs/Trip/a.jpg 2", "progress /Docs/Trip/a.jpg 2", "finished /Docs/Trip/a.jpg ok"], events.Seen);
    }

    [Fact]
    public async Task A_download_writes_the_files_and_refusals_have_a_kind()
    {
        var target = Path.Join(_temp, "out");

        var outcome = await _files.DownloadAsync("/Docs", target, null, Ct);

        Assert.True(outcome.Succeeded);
        Assert.Equal(["/Docs/A.txt", "/Docs/b.txt"], outcome.Files.Select(f => f.RemotePath));
        Assert.Equal("bee", File.ReadAllText(Path.Join(target, "b.txt")));
        Assert.Contains(outcome.Skipped, s => s.StartsWith("/Docs/Note", StringComparison.Ordinal));

        var again = await Assert.ThrowsAsync<DownloadTargetException>(() => _files.DownloadAsync("/Docs", target, null, Ct));
        Assert.Equal(DownloadRefusal.LocalFolderNotEmpty, again.Refusal);
    }

    // ---- Errors ----

    [Theory]
    [InlineData(10013, ProtonApiErrorKind.SessionEnded)]
    [InlineData(9001, ProtonApiErrorKind.HumanVerificationRequired)]
    [InlineData(2501, ProtonApiErrorKind.Other)]
    public async Task Proton_api_errors_come_out_as_the_library_s_own_exception(int code, ProtonApiErrorKind kind)
    {
        _drive.LookupFailure = new Proton.Sdk.Api.ProtonApiException("Refused", 422, code);

        var error = await Assert.ThrowsAsync<ProtonDriveApiException>(() => _files.ListAsync("/Docs", Ct));
        await Assert.ThrowsAsync<ProtonDriveApiException>(() => _files.MoveAsync(["/top.txt"], "/Docs", null, null, Ct));
        await Assert.ThrowsAsync<ProtonDriveApiException>(() => _files.DownloadAsync("/top.txt", _temp, null, Ct));

        Assert.Equal(kind, error.Kind);
        Assert.Equal(code, error.Code);
        Assert.Equal("Refused", error.Message);
        Assert.Equal(kind == ProtonApiErrorKind.SessionEnded, SyncFolders.IsSessionEnded(error));
    }

    // ---- Account and sync folders ----

    [Fact]
    public async Task An_account_without_a_saved_login_says_so()
    {
        var account = new ProtonDriveAccount(Options());

        Assert.False(account.HasSavedLogin);
        await Assert.ThrowsAsync<NotLoggedInException>(() => account.ResumeAsync(Ct));
        Assert.Equal(new LogoutResult(false, null), await account.LogoutAsync(Ct));
    }

    [Fact]
    public async Task Sync_folders_are_listed_with_their_attention_and_unknown_ones_are_refused()
    {
        var options = Options();
        var local = Directory.CreateDirectory(Path.Join(_temp, "local")).FullName;
        var store = new SyncPairStore(options);
        var pair = new SyncPair { Id = "p1", LocalPath = local, RemotePath = "/Docs", RemoteRootUid = "vol~docs" };
        store.Update(pairs =>
        {
            pairs.Add(pair);
            return true;
        });
        new SyncAttention(options).Raise(pair, SyncAttention.SessionEndedNotice);

        var folders = new SyncFolders(options);

        var folder = Assert.Single(folders.List());
        Assert.Equal(("p1", local, "/Docs"), (folder.Id, folder.LocalPath, folder.RemotePath));
        Assert.Contains("the Proton session has ended", folder.Attention);
        Assert.Equal(new SyncedFolder(local, "vol~docs"), Assert.Single(folders.AsSyncedFolders()));
        await Assert.ThrowsAsync<SyncFolderNotFoundException>(() => folders.RunOnceAsync(null!, "nope", null, null, Ct));
    }

    [Fact]
    public async Task A_deletion_is_planned_first_and_nothing_changes_until_it_is_carried_out()
    {
        var synced = new SyncedFolder("/home/me/Docs", _drive.Uid("/Docs").ToString());

        var plan = await _files.PlanDeletionAsync(["/Docs/A.txt", "/Docs/Sub"], recursive: true, permanent: false, [synced], Ct);

        Assert.True(plan.CanDelete);
        Assert.Equal([new DeletionItem("/Docs/A.txt", false), new DeletionItem("/Docs/Sub", true)], plan.Items);
        Assert.Equal(2, plan.SyncNotes.Count);
        Assert.True(_drive.Exists("/Docs/A.txt"));

        var result = await _files.DeleteAsync(plan, Ct);

        Assert.True(result.Succeeded);
        Assert.False(_drive.Exists("/Docs/A.txt"));
        Assert.Equal(plan.SyncNotes, result.SyncNotes);
    }

    [Fact]
    public async Task A_deletion_plan_with_problems_deletes_nothing()
    {
        var plan = await _files.PlanDeletionAsync(["/Docs/Sub", "/nope"], recursive: false, permanent: true, null, Ct);
        var result = await _files.DeleteAsync(plan, Ct);

        Assert.False(plan.CanDelete);
        Assert.Equal(plan.Problems, result.Problems);
        Assert.Empty(result.Items);
        Assert.Empty(_drive.DeleteCalls);
    }

    [Fact]
    public async Task Moves_and_new_folders_are_reported_as_each_one_is_done()
    {
        var moved = new List<MovedItem>();
        var created = new List<FolderCreation>();

        var move = await _files.MoveAsync(["/top.txt", "/Docs/A.txt"], "/Docs/Sub", null, moved.Add, Ct);
        var mkdir = await _files.CreateFoldersAsync(["/X", "/Y"], parents: false, created.Add, Ct);

        Assert.Equal(move.Items, moved);
        Assert.Equal(mkdir, created);
    }

    [Fact]
    public async Task A_synced_folder_is_added_creating_what_is_missing_and_removed_again()
    {
        var options = Options();
        var folders = new SyncFolders(options);
        var local = Path.Join(_temp, "Photos");

        var added = await folders.AddAsync(_drive, local, "/Pictures/2026", Ct);

        Assert.Equal((local, "/Pictures/2026"), (added.Folder.LocalPath, added.Folder.RemotePath));
        Assert.True(added.CreatedRemoteFolder);
        Assert.True(added.CreatedLocalFolder);
        Assert.False(added.BothMayHoldFiles);
        Assert.True(Directory.Exists(local));
        Assert.Equal(new SyncedFolder(local, _drive.Uid("/Pictures/2026").ToString()), Assert.Single(folders.AsSyncedFolders()));

        Assert.Equal(added.Folder, folders.Remove(added.Folder.Id));
        Assert.Empty(folders.List());
        Assert.True(Directory.Exists(local));
        Assert.Throws<SyncFolderNotFoundException>(() => folders.Remove(added.Folder.Id));
    }

    [Fact]
    public async Task Existing_folders_with_files_are_merged_by_the_first_sync()
    {
        var local = Directory.CreateDirectory(Path.Join(_temp, "Docs")).FullName;
        File.WriteAllText(Path.Join(local, "mine.txt"), "x");

        var added = await new SyncFolders(Options()).AddAsync(_drive, local, "/Docs", Ct);

        Assert.False(added.CreatedRemoteFolder);
        Assert.False(added.CreatedLocalFolder);
        Assert.True(added.BothMayHoldFiles);
    }

    [Theory]
    [InlineData("Docs/Inner", "/Elsewhere", nameof(SyncFolderRefusal.OverlapsSyncedFolder))]
    [InlineData("Other", "/Docs/Sub", nameof(SyncFolderRefusal.OverlapsSyncedRemoteFolder))]
    [InlineData("Other", "/top.txt/x", nameof(SyncFolderRefusal.RemoteNotAFolder))]
    [InlineData("config/inside", "/Elsewhere", nameof(SyncFolderRefusal.OverlapsAppFolder))]
    [InlineData("/", "/Elsewhere", nameof(SyncFolderRefusal.FileSystemRoot))]
    public async Task Folders_that_would_be_synced_twice_or_cannot_be_synced_are_refused(string local, string remote, string refusal)
    {
        var folders = new SyncFolders(Options());
        await folders.AddAsync(_drive, Path.Join(_temp, "Docs"), "/Docs", Ct);
        var created = _drive.CreatedFolders.Count;

        var refused = await Assert.ThrowsAsync<SyncFolderRefusedException>(() => folders.AddAsync(_drive, Path.IsPathRooted(local) ? local : Path.Join(_temp, local), remote, Ct));

        Assert.Equal(Enum.Parse<SyncFolderRefusal>(refusal), refused.Refusal);
        Assert.Single(folders.List());
        Assert.Equal(created, _drive.CreatedFolders.Count);
    }

    [Fact]
    public async Task A_remote_folder_synced_under_another_path_is_refused()
    {
        var folders = new SyncFolders(Options());
        await folders.AddAsync(_drive, Path.Join(_temp, "One"), "/Docs", Ct);

        // The settings still have the old path after the folder was moved on Proton Drive.
        _drive.Folder("/Moved");
        new SyncPairStore(Options()).Update(pairs =>
        {
            pairs[0] = pairs[0] with { RemotePath = "/Before" };
            return true;
        });

        var refused = await Assert.ThrowsAsync<SyncFolderRefusedException>(() => folders.AddAsync(_drive, Path.Join(_temp, "Two"), "/Docs", Ct));

        Assert.Equal(SyncFolderRefusal.AlreadySynced, refused.Refusal);
        Assert.False(Directory.Exists(Path.Join(_temp, "Two")));
    }

    [Theory]
    [InlineData("/a/b", "/a", true)]
    [InlineData("/a", "/a", true)]
    [InlineData("/ab", "/a", false)]
    [InlineData("/a/..b", "/a", true)]
    [InlineData("/a/..b/c", "/a", true)]
    [InlineData("/b", "/a", false)]
    [InlineData("/b/c", "/a", false)]
    [InlineData("/a", "/a/b", false)]
    public void A_local_folder_is_inside_another_by_path_parts(string path, string folder, bool inside)
    {
        Assert.Equal(inside, SyncFolders.IsSameOrInside(path, folder));
    }

    [Theory(Skip = "Windows paths", SkipUnless = nameof(IsWindows))]
    [InlineData(@"C:\a\b", @"C:\a", true)]
    [InlineData(@"C:\a", @"C:\a", true)]
    [InlineData(@"c:\A\b", @"C:\a", true)]
    [InlineData(@"C:\ab", @"C:\a", false)]
    [InlineData(@"C:\b\c", @"C:\a", false)]
    [InlineData(@"C:\a", @"C:\a\b", false)]
    [InlineData(@"D:\a", @"C:\a", false)]
    public void A_local_folder_is_inside_another_on_windows(string path, string folder, bool inside)
    {
        Assert.Equal(inside, SyncFolders.IsSameOrInside(path, folder));
    }

    public static bool IsWindows => OperatingSystem.IsWindows();

    private ProtonDriveOptions Options() => new()
    {
        ConfigDirectory = Path.Join(_temp, "config"),
        StateDirectory = Path.Join(_temp, "state"),
        AppVersion = "external-drive-test@1.0.0-stable",
        UserAgent = "test/1.0",
    };

    private sealed class Events : ITransferEvents
    {
        public List<string> Seen { get; } = [];

        public void Planned(TransferPlan plan) => Add($"planned {plan.Destination} {plan.FileCount} {plan.TotalBytes}");

        public void FoldersCreated(int count) => Add($"folders {count}");

        public void FileStarted(string remotePath, long size) => Add($"started {remotePath} {size}");

        public void FileProgress(string remotePath, long bytesSoFar) => Add($"progress {remotePath} {bytesSoFar}");

        public void Retrying(string remotePath, TimeSpan delay, string reason) => Add($"retrying {remotePath}");

        public void FileFinished(string remotePath, TransferFailure? failure) => Add($"finished {remotePath} {failure?.Message ?? "ok"}");

        private void Add(string text)
        {
            lock (Seen)
            {
                Seen.Add(text);
            }
        }
    }
}
