using System.Runtime.Versioning;
using NSkyLabs.ProtonDrive.Cli.Drive;
using NSkyLabs.ProtonDrive.Cli.Mcp;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;
using Proton.Drive.Sdk.Nodes;

namespace NSkyLabs.ProtonDrive.Sync.Tests;

[SupportedOSPlatform("linux")]
[Collection(ConsoleCollection.Name)]
public sealed class UploadServiceTests : IDisposable
{
    private readonly FakeDrive _drive = new();
    private readonly string _local = Directory.CreateTempSubdirectory("protondrive-upload-tests-").FullName;

    public UploadServiceTests()
    {
        // Remote: /Target/, /Target/existing.txt, /Target/Photos/, /Target/Photos/old.jpg, /file.txt
        _drive.Folder("/Target");
        _drive.File("/Target/existing.txt");
        _drive.Folder("/Target/Photos");
        _drive.File("/Target/Photos/old.jpg");
        _drive.File("/file.txt");
    }

    public void Dispose()
    {
        // An unreadable folder from a test would stop the cleanup.
        foreach (var directory in Directory.EnumerateDirectories(_local, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            catch (IOException)
            {
            }
        }

        Directory.Delete(_local, recursive: true);
    }

    private UploadService Service => new(_drive);

    // ---- The local path and the target folder ----

    [Theory]
    [InlineData("", "must not be empty")]
    [InlineData("   ", "must not be empty")]
    [InlineData("/", "Refusing to upload the file system root")]
    public async Task Bad_local_paths_are_refused(string path, string message)
    {
        var error = await Assert.ThrowsAsync<UploadTargetException>(() => Service.PrepareAsync(path, RemotePath.Parse("/Target"), CancellationToken.None));
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public async Task A_missing_local_path_is_refused()
    {
        var error = await Assert.ThrowsAsync<UploadTargetException>(() => Service.PrepareAsync(Path.Join(_local, "nope"), RemotePath.Parse("/Target"), CancellationToken.None));
        Assert.EndsWith("nope does not exist.", error.Message);
    }

    [Fact]
    public async Task The_target_must_be_an_existing_folder()
    {
        var file = Local("a.txt", "x");

        var notFolder = await Assert.ThrowsAsync<UploadTargetException>(() => Service.PrepareAsync(file, RemotePath.Parse("/file.txt"), CancellationToken.None));
        Assert.Equal("/file.txt is not a folder.", notFolder.Message);
        Assert.Equal((UploadRefusal.TargetNotAFolder, "/file.txt"), (notFolder.Refusal, notFolder.Path));
        await Assert.ThrowsAsync<RemotePathNotFoundException>(() => Service.PrepareAsync(file, RemotePath.Parse("/Nowhere"), CancellationToken.None));
    }

    // ---- Planning: every name is checked before anything is sent ----

    [Fact]
    public async Task A_new_file_is_planned_with_its_size()
    {
        var plan = await Plan(Local("new.txt", "hello"), "/Target");

        Assert.True(plan.CanUpload);
        var file = Assert.Single(plan.Files);
        Assert.Equal("/Target/new.txt", file.RemoteDisplayPath);
        Assert.Equal(5, plan.TotalBytes);
        Assert.Empty(plan.FoldersToCreate);
    }

    [Fact]
    public async Task A_file_never_replaces_an_existing_file_or_folder()
    {
        var plan = await Plan(Local("existing.txt", "new content"), "/Target");
        Assert.Equal(["/Target/existing.txt (file)"], plan.Conflicts);
        Assert.False(plan.CanUpload);

        var folderNamed = await Plan(Local("Photos", "a file called Photos"), "/Target");
        Assert.Equal(["/Target/Photos (folder)"], folderNamed.Conflicts);
    }

    [Fact]
    public async Task A_folder_is_uploaded_into_a_new_remote_folder_with_everything_in_it()
    {
        Local("Trip/day1/a.jpg", "aa");
        Local("Trip/day1/b.jpg", "bbb");
        Local("Trip/notes.txt", "n");

        var plan = await Plan(Path.Join(_local, "Trip"), "/Target");

        Assert.True(plan.CanUpload);
        Assert.Equal(["/Target/Trip", "/Target/Trip/day1"], plan.FoldersToCreate.Select(f => f.DisplayPath));
        Assert.Equal(["/Target/Trip/notes.txt", "/Target/Trip/day1/a.jpg", "/Target/Trip/day1/b.jpg"], plan.Files.Select(f => f.RemoteDisplayPath));
        Assert.Equal(6, plan.TotalBytes);
    }

    [Fact]
    public async Task A_local_folder_merges_into_an_existing_remote_folder_of_the_same_name()
    {
        Local("Photos/new.jpg", "n");

        var plan = await Plan(Path.Join(_local, "Photos"), "/Target");

        Assert.True(plan.CanUpload);
        Assert.Empty(plan.FoldersToCreate);
        Assert.Equal("/Target/Photos/new.jpg", Assert.Single(plan.Files).RemoteDisplayPath);
    }

    [Fact]
    public async Task Inside_a_merged_folder_an_existing_name_is_a_conflict_and_nothing_is_uploaded()
    {
        Local("Photos/new.jpg", "n");
        Local("Photos/old.jpg", "o");

        var plan = await Plan(Path.Join(_local, "Photos"), "/Target");

        Assert.Equal(["/Target/Photos/old.jpg (file)"], plan.Conflicts);
        Assert.False(plan.CanUpload);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service.ExecuteAsync(plan, new Observer(), CancellationToken.None));
        Assert.Empty(_drive.Uploads);
        Assert.Empty(_drive.CreatedFolders);
    }

    [Fact]
    public async Task A_local_folder_where_a_remote_file_has_its_name_is_a_conflict()
    {
        Directory.CreateDirectory(Path.Join(_local, "existing.txt"));

        var plan = await Plan(Path.Join(_local, "existing.txt"), "/Target");

        Assert.Equal(["/Target/existing.txt (file)"], plan.Conflicts);
    }

    [Fact]
    public async Task An_item_in_the_remote_trash_does_not_hold_its_name()
    {
        _drive.File("/Target/gone.txt", trashed: true);

        var plan = await Plan(Local("gone.txt", "x"), "/Target");

        Assert.True(plan.CanUpload);
    }

    [Fact]
    public async Task Symbolic_links_are_skipped_and_never_followed()
    {
        Local("Folder/real.txt", "r");
        var outside = Local("outside/secret.txt", "s");
        File.CreateSymbolicLink(Path.Join(_local, "Folder", "link.txt"), outside);
        Directory.CreateSymbolicLink(Path.Join(_local, "Folder", "linked-dir"), Path.Join(_local, "outside"));

        var plan = await Plan(Path.Join(_local, "Folder"), "/Target");

        Assert.Equal(["/Target/Folder/real.txt"], plan.Files.Select(f => f.RemoteDisplayPath));
        Assert.Equal(2, plan.Skipped.Count);
        Assert.All(plan.Skipped, s => Assert.EndsWith("(symbolic link)", s));
        Assert.DoesNotContain(plan.Files, f => f.Name == "secret.txt");
    }

    [Fact]
    public async Task An_unreadable_local_folder_stops_the_plan()
    {
        if (Environment.UserName == "root")
        {
            return; // root reads everything
        }

        Local("Folder/locked/x.txt", "x");
        File.SetUnixFileMode(Path.Join(_local, "Folder", "locked"), UnixFileMode.None);

        var error = await Assert.ThrowsAsync<UploadTargetException>(() => Plan(Path.Join(_local, "Folder"), "/Target"));
        Assert.StartsWith("Cannot read ", error.Message);
    }

    [Fact]
    public async Task Planning_changes_nothing()
    {
        Local("Trip/a.jpg", "a");

        await Plan(Path.Join(_local, "Trip"), "/Target");

        Assert.Empty(_drive.CreatedFolders);
        Assert.Empty(_drive.Uploads);
    }

    // ---- Uploading ----

    [Fact]
    public async Task Folders_are_created_parents_first_and_files_go_into_them()
    {
        Local("Trip/day1/morning/a.jpg", "aa");
        Local("Trip/day2/b.jpg", "bbb");
        Local("Trip/notes.txt", "n");
        var modified = new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Join(_local, "Trip", "notes.txt"), modified);

        var (plan, result) = await Upload(Path.Join(_local, "Trip"), "/Target");

        Assert.Null(result.StoppedBecause);
        Assert.Equal(4, result.FoldersCreated);
        Assert.Equal(3, result.Succeeded);
        Assert.True(_drive.Exists("/Target/Trip/day1/morning/a.jpg"));
        Assert.True(_drive.Exists("/Target/Trip/day2/b.jpg"));
        Assert.True(_drive.Exists("/Target/Trip/notes.txt"));
        Assert.Equal("Trip", _drive.CreatedFolders[0].Name);
        Assert.Equal("morning", _drive.CreatedFolders[^1].Name);

        var notes = _drive.Uploads.Single(u => u.Name == "notes.txt");
        Assert.Equal(modified, notes.LastModificationTime);
        Assert.Equal("text/plain", notes.MediaType);
        Assert.Equal("image/jpeg", _drive.Uploads.Single(u => u.Name == "a.jpg").MediaType);
    }

    [Fact]
    public async Task A_folder_that_appears_after_the_check_stops_the_upload_before_any_file()
    {
        Local("Trip/a.jpg", "a");
        var plan = await Plan(Path.Join(_local, "Trip"), "/Target");
        _drive.BeforeCreate = (parent, name) =>
        {
            if (name == "Trip" && !_drive.Exists("/Target/Trip"))
            {
                _drive.AddNode(parent, "Trip", isFolder: true);
            }
        };

        var result = await Service.ExecuteAsync(plan, new Observer(), CancellationToken.None);

        Assert.Equal("/Target/Trip appeared on Proton Drive after the check. Stopped; nothing was overwritten.", result.StoppedBecause);
        Assert.Empty(result.Files);
        Assert.Empty(_drive.Uploads);
    }

    [Fact]
    public async Task A_file_that_appears_after_the_check_fails_alone_and_is_not_overwritten()
    {
        Local("Trip/a.jpg", "a");
        Local("Trip/b.jpg", "b");
        var plan = await Plan(Path.Join(_local, "Trip"), "/Target");
        Node? appeared = null;
        _drive.BeforeCreate = (parent, name) =>
        {
            if (name == "b.jpg" && appeared is null)
            {
                appeared = _drive.AddNode(parent, "b.jpg", isFolder: false);
            }
        };

        var result = await Service.ExecuteAsync(plan, new Observer(), CancellationToken.None);

        Assert.Equal(1, result.Succeeded);
        Assert.Equal("it appeared on Proton Drive after the check; not overwritten", result.Files.Single(f => f.File.Name == "b.jpg").Error);
        Assert.Equal(TransferFailureKind.RemoteNameTaken, result.Files.Single(f => f.File.Name == "b.jpg").Failure?.Kind);
        Assert.DoesNotContain(_drive.Uploads, u => u.Name == "b.jpg");
    }

    [Fact]
    public async Task A_failed_file_is_reported_and_the_others_are_still_uploaded()
    {
        Local("Trip/a.jpg", "a");
        Local("Trip/b.jpg", "b");
        _drive.FailUploadNames.Add("a.jpg");
        var observer = new Observer();

        var (_, result) = await Upload(Path.Join(_local, "Trip"), "/Target", observer);

        Assert.Equal((1, 1), (result.Succeeded, result.Failed));
        Assert.Equal("upload broke", result.Files.Single(f => f.File.Name == "a.jpg").Error);
        Assert.Equal(TransferFailureKind.Failed, result.Files.Single(f => f.File.Name == "a.jpg").Failure?.Kind);
        Assert.Contains("finished /Target/Trip/a.jpg: upload broke", observer.Events);
        Assert.Contains("finished /Target/Trip/b.jpg: ok", observer.Events);
    }

    [Fact]
    public async Task Retries_and_progress_are_reported()
    {
        Local("Trip/a.jpg", "abc");
        _drive.RetryUploadNames.Add("a.jpg");
        var observer = new Observer();

        await Upload(Path.Join(_local, "Trip"), "/Target", observer);

        Assert.Equal(
            ["folders 1", "started /Target/Trip/a.jpg", "retrying /Target/Trip/a.jpg in 2s: connection reset", "progress /Target/Trip/a.jpg 3", "finished /Target/Trip/a.jpg: ok"],
            observer.Events);
    }

    [Fact]
    public async Task At_most_four_files_are_uploaded_at_once()
    {
        for (var i = 0; i < 12; i++)
        {
            Local($"Many/{i}.txt", "x");
        }

        _drive.UploadDelay = TimeSpan.FromMilliseconds(30);

        var (_, result) = await Upload(Path.Join(_local, "Many"), "/Target");

        Assert.Equal(12, result.Succeeded);
        Assert.InRange(_drive.MaxConcurrentUploads, 2, UploadService.MaxParallelFiles);
    }

    [Fact]
    public async Task Results_keep_the_order_of_the_plan()
    {
        for (var i = 0; i < 6; i++)
        {
            Local($"Many/{i}.txt", "x");
        }

        var (plan, result) = await Upload(Path.Join(_local, "Many"), "/Target");

        Assert.Equal(plan.Files, result.Files.Select(f => f.File));
    }

    // ---- The command ----

    [Fact]
    public async Task The_command_uploads_and_prints_a_summary()
    {
        Local("Trip/a.jpg", "a");

        var (exitCode, output) = await Command(Path.Join(_local, "Trip"), "/Target");

        Assert.Equal(0, exitCode);
        Assert.StartsWith("Checking /Target for existing items ...", output);
        Assert.Contains("Created 1 folder(s).", output);
        Assert.Contains("Uploaded 1 of 1 file(s)", output);
        Assert.Contains("to /Target", output);
    }

    [Fact]
    public async Task The_command_lists_conflicts_and_uploads_nothing()
    {
        for (var i = 0; i < 23; i++)
        {
            _drive.File($"/Target/Photos/{i}.jpg");
            Local($"Photos/{i}.jpg", "x");
        }

        var (exitCode, output) = await Command(Path.Join(_local, "Photos"), "/Target");

        Assert.Equal(1, exitCode);
        Assert.Contains("23 item(s) already exist on Proton Drive:", output);
        Assert.Equal(UploadCommand.MaxConflictsShown, output.Split(Environment.NewLine).Count(l => l.StartsWith("  /Target/Photos/", StringComparison.Ordinal)));
        Assert.Contains("  ... and 3 more", output);
        Assert.EndsWith("Nothing was uploaded.", output);
        Assert.Empty(_drive.Uploads);
    }

    [Fact]
    public async Task The_command_reports_skipped_and_failed_files()
    {
        Local("Trip/a.jpg", "a");
        Local("Trip/b.jpg", "b");
        File.CreateSymbolicLink(Path.Join(_local, "Trip", "link"), Path.Join(_local, "Trip", "a.jpg"));
        _drive.FailUploadNames.Add("b.jpg");

        var (exitCode, output) = await Command(Path.Join(_local, "Trip"), "/Target");

        Assert.Equal(1, exitCode);
        Assert.Contains($"Skipping {Path.Join(_local, "Trip", "link")} (symbolic link)", output);
        Assert.Contains("Failed /Target/Trip/b.jpg: upload broke", output);
        Assert.Contains("Uploaded 1 of 2 file(s)", output);
        Assert.Contains("; skipped 1; 1 failed", output);
    }

    [Fact]
    public async Task The_command_says_why_it_stopped()
    {
        Local("Trip/a.jpg", "a");
        _drive.BeforeCreate = (parent, name) =>
        {
            if (name == "Trip" && !_drive.Exists("/Target/Trip"))
            {
                _drive.AddNode(parent, "Trip", isFolder: true);
            }
        };

        var (exitCode, output) = await Command(Path.Join(_local, "Trip"), "/Target");

        Assert.Equal(1, exitCode);
        Assert.EndsWith("/Target/Trip appeared on Proton Drive after the check. Stopped; nothing was overwritten.", output);
    }

    // ---- Helpers ----

    /// <summary>Creates a local file (and its folders) under the test folder; returns its full path.</summary>
    private string Local(string relativePath, string content)
    {
        var path = Path.Join(_local, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private async Task<UploadPlan> Plan(string localPath, string target)
    {
        var request = await Service.PrepareAsync(localPath, RemotePath.Parse(target), CancellationToken.None);
        return await Service.PlanAsync(request, CancellationToken.None);
    }

    private async Task<(UploadPlan Plan, UploadResult Result)> Upload(string localPath, string target, Observer? observer = null)
    {
        var plan = await Plan(localPath, target);
        Assert.True(plan.CanUpload);
        return (plan, await Service.ExecuteAsync(plan, observer ?? new Observer(), CancellationToken.None));
    }

    private Task<(int ExitCode, string Output)> Command(string localPath, string target) =>
        CommandCapture.RunAsync(() => UploadCommand.RunAsync(Service, localPath, target, showProgress: false, CancellationToken.None), CancellationToken.None);

    private sealed class Observer : IUploadObserver
    {
        public List<string> Events { get; } = [];

        public void FoldersCreated(int count) => Add($"folders {count}");

        public object? FileStarted(FileToUpload file)
        {
            Add($"started {file.RemoteDisplayPath}");
            return file;
        }

        public void Progress(object? token, long uploadedBytes) => Add($"progress {((FileToUpload)token!).RemoteDisplayPath} {uploadedBytes}");

        public void Retrying(FileToUpload file, TimeSpan delay, string reason) => Add($"retrying {file.RemoteDisplayPath} in {delay.TotalSeconds:0}s: {reason}");

        public void FileFinished(object? token, FileToUpload file, TransferFailure? failure) => Add($"finished {file.RemoteDisplayPath}: {failure?.Message ?? "ok"}");

        private void Add(string text)
        {
            lock (Events)
            {
                Events.Add(text);
            }
        }
    }
}
