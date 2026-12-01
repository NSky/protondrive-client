using System.Runtime.Versioning;
using NSkyLabs.ProtonDrive.Cli.Drive;
using NSkyLabs.ProtonDrive.Tests;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;
using Proton.Drive.Sdk;
using Proton.Drive.Sdk.Nodes;
using Proton.Sdk;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

[SupportedOSPlatform("linux")]
[Collection(ConsoleCollection.Name)]
public sealed class DownloadCommandTests : IDisposable
{
    private static readonly DateTimeOffset Modified = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);

    private readonly FakeDrive _drive = new();

    private readonly string _temp = Directory.CreateTempSubdirectory("protondrive-download-tests-").FullName;

    public DownloadCommandTests()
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

    private string Out => Path.Join(_temp, "out");

    // ---- The command ----

    [Fact]
    public async Task The_command_skips_and_summarizes()
    {
        var (exitCode, output) = await Command("/Docs", Out);

        Assert.Equal(0, exitCode);
        Assert.Contains("Skipping /Docs/Note (Proton Docs/Sheets document, no file content)", output);
        Assert.Contains("Downloaded 2 of 2 file(s)", output);
        Assert.Contains($"to {Out}; skipped 1", output);
    }

    [Fact]
    public async Task The_command_downloads_a_single_file()
    {
        var (exitCode, output) = await Command("/single.txt", Out);

        Assert.Equal(0, exitCode);
        Assert.StartsWith("Downloaded 1 of 1 file(s), ", output);
        Assert.EndsWith($" to {Out}", output);
        Assert.DoesNotContain(Environment.NewLine, output);
    }

    [Fact]
    public async Task The_command_reports_failures_with_exit_code_1()
    {
        _drive.FailDownloadNames.Add("inner.txt");

        var (exitCode, output) = await Command("/Docs", Out);

        Assert.Equal(1, exitCode);
        Assert.Contains("Failed /Docs/Sub/inner.txt: network broke", output);
        Assert.Contains("Downloaded 1 of 2 file(s)", output);
        Assert.EndsWith("; skipped 1; 1 failed", output);
    }

    // ---- Helpers ----

    private Task<(int ExitCode, string Output)> Command(string remotePath, string localFolder) =>
        ConsoleCapture.RunAsync(() => DownloadCommand.RunAsync(new DriveFiles(_drive), remotePath, localFolder, showProgress: false, CancellationToken.None));
}
