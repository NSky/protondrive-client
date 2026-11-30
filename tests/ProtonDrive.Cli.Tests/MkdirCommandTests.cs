using NSkyLabs.ProtonDrive.Cli.Drive;
using NSkyLabs.ProtonDrive.Tests;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

[Collection(ConsoleCollection.Name)]
public sealed class MkdirCommandTests
{
    private readonly FakeDrive _drive = new();

    public MkdirCommandTests()
    {
        // /Docs/, /Docs/report.txt, /file.txt
        _drive.Folder("/Docs");
        _drive.File("/Docs/report.txt");
        _drive.File("/file.txt");
    }

    // ---- The command ----

    [Fact]
    public async Task The_command_prints_each_folder_created()
    {
        var (exitCode, output) = await Command(["/Docs/a/b"], parents: true);

        Assert.Equal(0, exitCode);
        Assert.Equal("Created /Docs/a" + Environment.NewLine + "Created /Docs/a/b", output);
    }

    [Fact]
    public async Task The_command_reports_failures_and_exits_1()
    {
        var (exitCode, output) = await Command(["/Docs/One", "/file.txt"], parents: false);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            string.Join(Environment.NewLine, "Created /Docs/One", "/file.txt already exists and is a file.", "1 of 2 folder(s) could not be created."),
            output);
    }

    [Fact]
    public async Task The_command_says_which_option_creates_missing_parents()
    {
        var (exitCode, output) = await Command(["/Missing/Child"], parents: false);

        Assert.Equal(1, exitCode);
        Assert.StartsWith("/Missing does not exist. Use --parents (-p) to create missing parent folders.", output);
    }

    [Fact]
    public async Task The_command_refuses_the_root_before_creating_anything()
    {
        var (exitCode, output) = await Command(["/Docs/New", "/"], parents: false);

        Assert.Equal(1, exitCode);
        Assert.Equal("The root of My files already exists.", output);
        Assert.Empty(_drive.CreatedFolders);
    }

    // ---- Helpers ----

    private Task<(int ExitCode, string Output)> Command(string[] paths, bool parents) =>
        ConsoleCapture.RunAsync(() => MkdirCommand.RunAsync(new DriveFiles(_drive), paths, parents, CancellationToken.None));
}
