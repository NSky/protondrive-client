using System.Runtime.Versioning;
using NSkyLabs.ProtonDrive.Cli.Drive;
using NSkyLabs.ProtonDrive.Tests;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;
using Proton.Drive.Sdk.Nodes;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

[SupportedOSPlatform("linux")]
[Collection(ConsoleCollection.Name)]
public sealed class UploadCommandTests : IDisposable
{
    private readonly FakeDrive _drive = new();

    private readonly string _local = Directory.CreateTempSubdirectory("protondrive-upload-tests-").FullName;

    public UploadCommandTests()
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
        // An unreadable folder from a test would stop the cleanup. Windows has no Unix modes (and no such test).
        foreach (var directory in OperatingSystem.IsWindows() ? [] : Directory.EnumerateDirectories(_local, "*", SearchOption.AllDirectories))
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

    private Task<(int ExitCode, string Output)> Command(string localPath, string target) =>
        ConsoleCapture.RunAsync(() => UploadCommand.RunAsync(new DriveFiles(_drive), localPath, target, showProgress: false, CancellationToken.None));
}
