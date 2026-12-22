using System.Runtime.Versioning;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;
using Proton.Drive.Sdk;
using Proton.Drive.Sdk.Nodes;
using Proton.Sdk;

namespace NSkyLabs.ProtonDrive.Tests;

[SupportedOSPlatform("linux")]
public sealed class DownloadServiceTests : IDisposable
{
    private static readonly DateTimeOffset Modified = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);

    private readonly FakeDrive _drive = new();

    private readonly string _temp = Directory.CreateTempSubdirectory("protondrive-download-tests-").FullName;

    public DownloadServiceTests()
    {
        // /Docs/report.txt, /Docs/Sub/inner.txt, /Docs/Empty/, /Docs/Note (a Proton Doc), /single.txt
        _drive.Folder("/Docs");
        _drive.File("/Docs/report.txt", "report", modified: Modified);
        _drive.Folder("/Docs/Sub");
        _drive.File("/Docs/Sub/inner.txt", "inner");
        _drive.Folder("/Docs/Empty");
        _drive.File("/Docs/Note", "", mediaType: "application/vnd.proton.doc");
        _drive.File("/single.txt", "single", modified: Modified);
    }

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private DownloadService Service => new(_drive);

    private string Out => Path.Join(_temp, "out");

    // ---- The local folder and the remote item ----

    [Theory]
    [InlineData("", "must not be empty")]
    [InlineData("/", "Refusing to use the file system root")]
    public async Task Bad_local_folders_are_refused(string folder, string message)
    {
        var error = await Assert.ThrowsAsync<DownloadTargetException>(() => Service.PrepareAsync(RemotePath.Parse("/single.txt"), folder, CancellationToken.None));
        Assert.Contains(message, error.Message);
    }

    [Fact]
    public async Task A_local_file_is_not_a_folder()
    {
        var file = Path.Join(_temp, "a-file");
        File.WriteAllText(file, "x");

        var error = await Assert.ThrowsAsync<DownloadTargetException>(() => Service.PrepareAsync(RemotePath.Parse("/single.txt"), file, CancellationToken.None));
        Assert.Equal($"{file} is a file, not a folder.", error.Message);
    }

    [Fact]
    public async Task A_missing_remote_item_is_reported()
    {
        await Assert.ThrowsAsync<RemotePathNotFoundException>(() => Service.PrepareAsync(RemotePath.Parse("/nope"), Out, CancellationToken.None));
    }

    [Fact]
    public async Task A_folder_only_goes_into_an_empty_or_new_folder()
    {
        Directory.CreateDirectory(Out);
        Assert.NotNull(await Service.PrepareAsync(RemotePath.Parse("/Docs"), Out, CancellationToken.None));
        Assert.NotNull(await Service.PrepareAsync(RemotePath.Parse("/Docs"), Path.Join(_temp, "new"), CancellationToken.None));

        File.WriteAllText(Path.Join(Out, "mine.txt"), "keep me");
        var error = await Assert.ThrowsAsync<DownloadTargetException>(() => Service.PrepareAsync(RemotePath.Parse("/Docs"), Out, CancellationToken.None));
        Assert.Equal($"{Out} is not empty. Folders can only be downloaded into an empty or new folder.", error.Message);
        Assert.Equal((DownloadRefusal.LocalFolderNotEmpty, Out), (error.Refusal, error.Path));
    }

    // ---- A single file ----

    [Fact]
    public async Task A_file_is_planned_into_the_folder_without_creating_anything()
    {
        var plan = await Plan("/single.txt", Out);

        Assert.Equal(Path.Join(Out, "single.txt"), Assert.Single(plan.Files).LocalPath);
        Assert.False(Directory.Exists(Out));
    }

    [Fact]
    public async Task A_file_never_replaces_an_existing_file_folder_or_link()
    {
        Directory.CreateDirectory(Out);

        File.WriteAllText(Path.Join(Out, "single.txt"), "mine");
        await AssertAlreadyExists();
        File.Delete(Path.Join(Out, "single.txt"));

        Directory.CreateDirectory(Path.Join(Out, "single.txt"));
        await AssertAlreadyExists();
        Directory.Delete(Path.Join(Out, "single.txt"));

        File.CreateSymbolicLink(Path.Join(Out, "single.txt"), Path.Join(_temp, "nowhere"));
        await AssertAlreadyExists();

        async Task AssertAlreadyExists()
        {
            var error = await Assert.ThrowsAsync<DownloadTargetException>(() => Plan("/single.txt", Out));
            Assert.Equal($"{Path.Join(Out, "single.txt")} already exists.", error.Message);
            Assert.Equal(DownloadRefusal.LocalNameTaken, error.Refusal);
        }
    }

    [Fact]
    public async Task A_proton_doc_has_no_content_to_download()
    {
        var error = await Assert.ThrowsAsync<DownloadTargetException>(() => Plan("/Docs/Note", Out));
        Assert.Contains("Proton Docs/Sheets document", error.Message);
    }

    [Fact]
    public async Task A_file_whose_name_cannot_be_decrypted_is_refused()
    {
        var request = await Service.PrepareAsync(RemotePath.Parse("/single.txt"), Out, CancellationToken.None);
        var undecryptable = request with { Node = request.Node with { Name = new InvalidDataException("bad key") } };

        var error = await Assert.ThrowsAsync<DownloadTargetException>(() => Service.PlanAsync(undecryptable, CancellationToken.None));
        Assert.Equal("/single.txt: the file name could not be decrypted.", error.Message);
    }

    [Fact]
    public async Task A_file_is_written_with_its_content_and_modification_time()
    {
        var (_, result) = await Download("/single.txt", Out);

        Assert.Equal(1, result.Succeeded);
        var path = Path.Join(Out, "single.txt");
        Assert.Equal("single", File.ReadAllText(path));
        Assert.Equal(Modified.UtcDateTime, File.GetLastWriteTimeUtc(path));
        Assert.Equal(["single.txt"], Directory.EnumerateFileSystemEntries(Out).Select(Path.GetFileName));
    }

    // ---- A folder ----

    [Fact]
    public async Task A_folder_is_planned_in_path_order_with_its_empty_folders()
    {
        var plan = await Plan("/Docs", Out);

        Assert.Equal([Path.Join(Out, "Empty"), Path.Join(Out, "Sub")], plan.FoldersToCreate);
        Assert.Equal(["/Docs/Sub/inner.txt", "/Docs/report.txt"], plan.Files.Select(f => f.RemotePath).Order(StringComparer.Ordinal));
        Assert.Equal(plan.Files.Select(f => f.RemotePath).Order(StringComparer.Ordinal), plan.Files.Select(f => f.RemotePath));
        Assert.Equal(["/Docs/Note (Proton Docs/Sheets document, no file content)"], plan.Skipped);
        Assert.Equal(11, plan.TotalBytes);
        Assert.False(Directory.Exists(Out));
    }

    [Fact]
    public async Task A_folder_s_contents_are_mirrored()
    {
        var (_, result) = await Download("/Docs", Out);

        Assert.Equal(2, result.Succeeded);
        Assert.Equal("report", File.ReadAllText(Path.Join(Out, "report.txt")));
        Assert.Equal("inner", File.ReadAllText(Path.Join(Out, "Sub", "inner.txt")));
        Assert.True(Directory.Exists(Path.Join(Out, "Empty")));
        Assert.Equal(Modified.UtcDateTime, File.GetLastWriteTimeUtc(Path.Join(Out, "report.txt")));
        Assert.False(File.Exists(Path.Join(Out, "Note")));
    }

    [Fact]
    public async Task The_whole_drive_can_be_downloaded_from_the_root()
    {
        var (plan, result) = await Download("/", Out);

        Assert.Equal(3, result.Succeeded);
        Assert.Contains("/Docs/report.txt", plan.Files.Select(f => f.RemotePath));
        Assert.True(File.Exists(Path.Join(Out, "Docs", "Sub", "inner.txt")));
    }

    [Fact]
    public async Task Trashed_items_are_not_downloaded()
    {
        _drive.File("/Docs/old.txt", trashed: true);

        var plan = await Plan("/Docs", Out);

        Assert.DoesNotContain(plan.Files, f => f.RemotePath.EndsWith("old.txt", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_item_whose_name_cannot_be_decrypted_is_skipped()
    {
        _drive.File("/Docs/secret.txt", decryptable: false);

        var plan = await Plan("/Docs", Out);

        Assert.Contains(plan.Skipped, s => s.StartsWith("/Docs/<undecryptable name", StringComparison.Ordinal));
        Assert.Equal(2, plan.Files.Count);
    }

    [Fact]
    public async Task Remote_names_cannot_escape_the_local_folder()
    {
        var docs = _drive.Uid("/Docs");
        _drive.AddNode(docs, "..", isFolder: false);
        _drive.AddNode(docs, ".", isFolder: true);

        var (plan, result) = await Download("/Docs", Out);

        Assert.All(plan.Files, f => Assert.StartsWith(Out + Path.DirectorySeparatorChar, f.LocalPath, StringComparison.Ordinal));
        Assert.All(plan.FoldersToCreate, f => Assert.StartsWith(Out + Path.DirectorySeparatorChar, f, StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Join(Out, "__")));
        Assert.True(Directory.Exists(Path.Join(Out, "_")));
        Assert.Equal(0, result.Failed);
        Assert.False(File.Exists(Path.Join(_temp, "..")));
    }

    [Fact]
    public async Task Names_that_become_the_same_locally_get_a_number()
    {
        var docs = _drive.Uid("/Docs");
        _drive.AddNode(docs, "a\0b.txt", isFolder: false);
        _drive.AddNode(docs, "a_b.txt", isFolder: false);

        var (_, result) = await Download("/Docs", Out);

        Assert.Equal(0, result.Failed);
        Assert.True(File.Exists(Path.Join(Out, "a_b.txt")));
        Assert.True(File.Exists(Path.Join(Out, "a_b (2).txt")));
    }

    // ---- Symbolic links and folders put in place after planning ----

    [Fact]
    public async Task A_download_folder_that_is_a_link_on_purpose_is_used()
    {
        var elsewhere = Directory.CreateDirectory(Path.Join(_temp, "elsewhere")).FullName;
        Directory.CreateSymbolicLink(Out, elsewhere);

        var (_, result) = await Download("/Docs", Out);

        Assert.Equal(2, result.Succeeded);
        Assert.Equal("inner", File.ReadAllText(Path.Join(elsewhere, "Sub", "inner.txt")));
    }

    [Fact]
    public async Task A_link_put_where_the_new_download_folder_goes_is_refused()
    {
        var plan = await Plan("/single.txt", Out);
        var elsewhere = Directory.CreateDirectory(Path.Join(_temp, "elsewhere")).FullName;
        Directory.CreateSymbolicLink(Out, elsewhere);

        var error = await Assert.ThrowsAsync<DownloadTargetException>(() => Service.ExecuteAsync(plan, new Observer(), CancellationToken.None));

        Assert.Equal((DownloadRefusal.LocalFolderChanged, Out), (error.Refusal, error.Path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
    }

    [Fact]
    public async Task A_link_put_in_place_of_the_download_folder_is_refused()
    {
        Directory.CreateDirectory(Out);
        var plan = await Plan("/single.txt", Out);
        Directory.Delete(Out);
        var elsewhere = Directory.CreateDirectory(Path.Join(_temp, "elsewhere")).FullName;
        Directory.CreateSymbolicLink(Out, elsewhere);

        var error = await Assert.ThrowsAsync<DownloadTargetException>(() => Service.ExecuteAsync(plan, new Observer(), CancellationToken.None));

        Assert.Equal(DownloadRefusal.LocalFolderChanged, error.Refusal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
    }

    [Fact]
    public async Task A_download_folder_link_that_now_leads_elsewhere_is_refused()
    {
        var first = Directory.CreateDirectory(Path.Join(_temp, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Join(_temp, "second")).FullName;
        Directory.CreateSymbolicLink(Out, first);
        var plan = await Plan("/single.txt", Out);
        Directory.Delete(Out);
        Directory.CreateSymbolicLink(Out, second);

        var error = await Assert.ThrowsAsync<DownloadTargetException>(() => Service.ExecuteAsync(plan, new Observer(), CancellationToken.None));

        Assert.Equal(DownloadRefusal.LocalFolderChanged, error.Refusal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(second));
    }

    [Fact]
    public async Task A_download_folder_removed_since_planning_is_created_again()
    {
        Directory.CreateDirectory(Out);
        var plan = await Plan("/single.txt", Out);
        Directory.Delete(Out);

        var result = await Service.ExecuteAsync(plan, new Observer(), CancellationToken.None);

        Assert.Equal(1, result.Succeeded);
        Assert.Equal("single", File.ReadAllText(Path.Join(Out, "single.txt")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Anything_put_where_a_new_subfolder_goes_is_refused(bool link)
    {
        var plan = await Plan("/Docs", Out);
        Directory.CreateDirectory(Out);
        var elsewhere = Directory.CreateDirectory(Path.Join(_temp, "elsewhere")).FullName;
        var sub = Path.Join(Out, "Sub");
        if (link)
        {
            Directory.CreateSymbolicLink(sub, elsewhere);
        }
        else
        {
            Directory.CreateDirectory(sub);
        }

        var error = await Assert.ThrowsAsync<DownloadTargetException>(() => Service.ExecuteAsync(plan, new Observer(), CancellationToken.None));

        Assert.Equal((DownloadRefusal.LocalFolderChanged, sub), (error.Refusal, error.Path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
        Assert.False(File.Exists(Path.Join(Out, "report.txt")));
    }

    // ---- Interrupted and failed downloads ----

    [Fact]
    public async Task A_failed_download_leaves_neither_a_truncated_file_nor_a_part_file()
    {
        _drive.FailDownloadNames.Add("report.txt");

        var (_, result) = await Download("/Docs", Out);

        Assert.Equal((1, 1), (result.Succeeded, result.Failed));
        Assert.Equal("network broke", result.Files.Single(f => f.File.RemotePath == "/Docs/report.txt").Error);
        Assert.Equal(TransferFailureKind.Failed, result.Files.Single(f => f.File.RemotePath == "/Docs/report.txt").Failure?.Kind);
        Assert.False(File.Exists(Path.Join(Out, "report.txt")));
        Assert.Empty(Directory.EnumerateFiles(Out, "*" + DownloadService.PartialSuffix, SearchOption.AllDirectories));
        Assert.True(File.Exists(Path.Join(Out, "Sub", "inner.txt")));
    }

    [Fact]
    public async Task A_file_that_appears_locally_during_the_download_is_not_overwritten()
    {
        _drive.BeforeDownload = file =>
        {
            if (file.Name.GetValueOrDefault() == "single.txt")
            {
                File.WriteAllText(Path.Join(Out, "single.txt"), "mine");
            }
        };

        var (_, result) = await Download("/single.txt", Out);

        Assert.Equal(1, result.Failed);
        Assert.Equal(TransferFailureKind.LocalNameTaken, Assert.Single(result.Files).Failure?.Kind);
        Assert.Equal("mine", File.ReadAllText(Path.Join(Out, "single.txt")));
        Assert.False(File.Exists(Path.Join(Out, "single.txt" + DownloadService.PartialSuffix)));
    }

    [Fact]
    public async Task A_part_file_left_by_an_earlier_run_is_replaced()
    {
        Directory.CreateDirectory(Out);
        File.WriteAllText(Path.Join(Out, "single.txt" + DownloadService.PartialSuffix), "stale half download");

        var (_, result) = await Download("/single.txt", Out);

        Assert.Equal(1, result.Succeeded);
        Assert.Equal("single", File.ReadAllText(Path.Join(Out, "single.txt")));
        Assert.False(File.Exists(Path.Join(Out, "single.txt" + DownloadService.PartialSuffix)));
    }

    [Fact]
    public async Task Retries_and_progress_are_reported()
    {
        _drive.RetryDownloadNames.Add("single.txt");
        var observer = new Observer();

        await Download("/single.txt", Out, observer);

        Assert.Equal(
            ["started /single.txt", "retrying /single.txt in 2s: connection reset", "progress /single.txt 6", "finished /single.txt: ok"],
            observer.Events);
    }

    [Fact]
    public async Task At_most_four_files_are_downloaded_at_once()
    {
        _drive.Folder("/Many");
        for (var i = 0; i < 12; i++)
        {
            _drive.File($"/Many/{i}.txt", "x");
        }

        _drive.DownloadDelay = TimeSpan.FromMilliseconds(30);

        var (_, result) = await Download("/Many", Out);

        Assert.Equal(12, result.Succeeded);
        Assert.InRange(_drive.MaxConcurrentDownloads, 2, DownloadService.MaxParallelFiles);
    }

    // ---- Helpers ----

    private async Task<DownloadPlan> Plan(string remotePath, string localFolder)
    {
        var request = await Service.PrepareAsync(RemotePath.Parse(remotePath), localFolder, CancellationToken.None);
        return await Service.PlanAsync(request, CancellationToken.None);
    }

    private async Task<(DownloadPlan Plan, DownloadResult Result)> Download(string remotePath, string localFolder, Observer? observer = null)
    {
        var plan = await Plan(remotePath, localFolder);
        return (plan, await Service.ExecuteAsync(plan, observer ?? new Observer(), CancellationToken.None));
    }

    private sealed class Observer : IDownloadObserver
    {
        public List<string> Events { get; } = [];

        public object? FileStarted(FileToDownload file)
        {
            Add($"started {file.RemotePath}");
            return file;
        }

        public void Progress(object? token, long downloadedBytes) => Add($"progress {((FileToDownload)token!).RemotePath} {downloadedBytes}");

        public void Retrying(FileToDownload file, TimeSpan delay, string reason) => Add($"retrying {file.RemotePath} in {delay.TotalSeconds:0}s: {reason}");

        public void FileFinished(object? token, FileToDownload file, TransferFailure? failure) => Add($"finished {file.RemotePath}: {failure?.Message ?? "ok"}");

        private void Add(string text)
        {
            lock (Events)
            {
                Events.Add(text);
            }
        }
    }
}
