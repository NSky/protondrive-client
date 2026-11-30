using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;

namespace NSkyLabs.ProtonDrive.Tests;

public sealed class MkdirServiceTests
{
    private readonly FakeDrive _drive = new();

    public MkdirServiceTests()
    {
        // /Docs/, /Docs/report.txt, /file.txt
        _drive.Folder("/Docs");
        _drive.File("/Docs/report.txt");
        _drive.File("/file.txt");
    }

    private MkdirService Service => new(_drive);

    // ---- Without --parents ----

    [Fact]
    public async Task A_folder_is_created_in_an_existing_folder()
    {
        var result = Assert.Single(await Create(["/Docs/New"]));

        Assert.True(result.Succeeded);
        Assert.Equal(["/Docs/New"], result.Created);
        Assert.True(_drive.Exists("/Docs/New"));
    }

    [Fact]
    public async Task An_existing_folder_is_an_error_without_parents()
    {
        var result = Assert.Single(await Create(["/Docs"]));

        Assert.Equal(new MkdirProblem(MkdirProblemKind.AlreadyExists, "/Docs"), result.Problem);
        Assert.Equal("/Docs already exists.", result.Problem!.Message);
        Assert.Empty(_drive.CreatedFolders);
    }

    [Fact]
    public async Task A_missing_parent_is_an_error_without_parents_and_nothing_is_created()
    {
        var result = Assert.Single(await Create(["/Missing/Child"]));

        Assert.Equal(new MkdirProblem(MkdirProblemKind.ParentMissing, "/Missing"), result.Problem);
        Assert.Empty(_drive.CreatedFolders);
    }

    [Fact]
    public async Task A_parent_created_earlier_in_the_same_run_counts_as_existing()
    {
        var results = await Create(["/A", "/A/B"]);

        Assert.All(results, r => Assert.True(r.Succeeded));
        Assert.True(_drive.Exists("/A/B"));
    }

    // ---- With --parents ----

    [Fact]
    public async Task Parents_creates_every_missing_folder_in_order()
    {
        var result = Assert.Single(await Create(["/Docs/a/b/c"], parents: true));

        Assert.Equal(["/Docs/a", "/Docs/a/b", "/Docs/a/b/c"], result.Created);
        Assert.Equal(["a", "b", "c"], _drive.CreatedFolders.Select(f => f.Name));
    }

    [Fact]
    public async Task With_parents_existing_folders_are_fine()
    {
        var result = Assert.Single(await Create(["/Docs"], parents: true));

        Assert.True(result.Succeeded);
        Assert.Empty(result.Created);
    }

    [Fact]
    public async Task Shared_parents_are_created_and_looked_up_once()
    {
        var results = await Create(["/x/y/one", "/x/y/two", "/x/three"], parents: true);

        Assert.Equal(["/x", "/x/y", "/x/y/one"], results[0].Created);
        Assert.Equal(["/x/y/two"], results[1].Created);
        Assert.Equal(["/x/three"], results[2].Created);
        Assert.Equal(5, _drive.CreatedFolders.Count);

        // One listing per name not yet known (x, y, one, two, three): folders already found or created are not listed again.
        Assert.Equal(5, _drive.ListByUidCalls);
    }

    // ---- Guardrails ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_is_never_replaced(bool parents)
    {
        var last = Assert.Single(await Create(["/file.txt"], parents));
        var middle = Assert.Single(await Create(["/Docs/report.txt/sub"], parents));

        Assert.Equal(new MkdirProblem(MkdirProblemKind.IsAFile, "/file.txt"), last.Problem);
        Assert.Equal(new MkdirProblem(MkdirProblemKind.IsAFile, "/Docs/report.txt"), middle.Problem);
        Assert.Empty(_drive.CreatedFolders);
    }

    [Fact]
    public async Task A_name_that_appears_meanwhile_is_reported_not_replaced()
    {
        _drive.BeforeCreate = (parent, name) =>
        {
            if (name == "Race")
            {
                _drive.AddNode(parent, "Race", isFolder: false);
            }
        };

        var result = Assert.Single(await Create(["/Docs/Race"]));

        Assert.Equal(new MkdirProblem(MkdirProblemKind.AppearedMeanwhile, "/Docs/Race"), result.Problem);
        Assert.Equal("/Docs/Race appeared on Proton Drive meanwhile. Nothing was replaced.", result.Problem!.Message);
        Assert.Empty(_drive.CreatedFolders);
    }

    [Fact]
    public async Task An_item_in_the_trash_does_not_hold_its_name()
    {
        _drive.File("/Docs/Old", trashed: true);

        var result = Assert.Single(await Create(["/Docs/Old"]));

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task One_failure_does_not_stop_the_other_paths()
    {
        var results = await Create(["/Docs/One", "/file.txt", "/Docs/Two"]);

        Assert.Equal([true, false, true], results.Select(r => r.Succeeded));
        Assert.True(_drive.Exists("/Docs/One"));
        Assert.True(_drive.Exists("/Docs/Two"));
    }

    [Fact]
    public async Task The_same_path_given_twice_is_created_once()
    {
        var results = await Create(["/Docs/New", "Docs/New", "/Docs/./New"]);

        Assert.True(Assert.Single(results).Succeeded);
    }

    [Fact]
    public async Task The_root_already_exists()
    {
        var results = await Create(["/", "/Docs/New"]);

        Assert.Equal(MkdirProblemKind.Root, results[0].Problem?.Kind);
        Assert.True(results[1].Succeeded);
    }

    // ---- Helpers ----

    private Task<IReadOnlyList<MkdirResult>> Create(string[] paths, bool parents = false) =>
        Service.CreateAsync(paths.Select(RemotePath.Parse).ToList(), parents, null, CancellationToken.None);
}
