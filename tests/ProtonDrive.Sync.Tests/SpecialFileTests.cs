using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NSkyLabs.ProtonDrive.Cli.Drive;
using NSkyLabs.ProtonDrive.Cli.Mcp;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;
using NSkyLabs.ProtonDrive.Core.IO;

namespace NSkyLabs.ProtonDrive.Sync.Tests;

/// <summary>
/// Named pipes, sockets and devices, which .NET shows as ordinary files. Every test that could read one has a timeout:
/// reading a FIFO with no writer blocks forever, so a regression hangs instead of failing.
/// </summary>
[SupportedOSPlatform("linux")]
[Collection(ConsoleCollection.Name)]
public sealed class SpecialFileTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private readonly string _local = Directory.CreateTempSubdirectory("protondrive-special-files-").FullName;
    private readonly List<Socket> _sockets = [];
    private readonly FakeDrive _drive = new();

    public SpecialFileTests()
    {
        _drive.Folder("/Target");
    }

    public void Dispose()
    {
        foreach (var socket in _sockets)
        {
            socket.Dispose();
        }

        Directory.Delete(_local, recursive: true);
    }

    // ---- The file type itself ----

    [Fact]
    public void Each_kind_of_entry_is_recognized()
    {
        var regular = Regular("a.txt");
        var folder = Directory.CreateDirectory(Path.Join(_local, "dir")).FullName;
        var link = Path.Join(_local, "link");
        File.CreateSymbolicLink(link, regular);

        Assert.Equal(LocalFileKind.Regular, LocalFileType.Get(regular));
        Assert.Equal(LocalFileKind.Directory, LocalFileType.Get(folder));
        Assert.Equal(LocalFileKind.SymbolicLink, LocalFileType.Get(link));
        Assert.Equal(LocalFileKind.NamedPipe, LocalFileType.Get(Fifo("pipe")));
        Assert.Equal(LocalFileKind.Socket, LocalFileType.Get(UnixSocket("sock")));
        Assert.Equal(LocalFileKind.CharacterDevice, LocalFileType.Get("/dev/null"));
        Assert.Equal(LocalFileKind.Missing, LocalFileType.Get(Path.Join(_local, "nope")));
        Assert.Equal(LocalFileKind.Missing, LocalFileType.Get(Path.Join(regular, "below-a-file")));
    }

    [Fact]
    public void A_link_to_a_fifo_is_a_link_not_a_fifo()
    {
        var link = Path.Join(_local, "link-to-pipe");
        File.CreateSymbolicLink(link, Fifo("pipe"));

        Assert.Equal(LocalFileKind.SymbolicLink, LocalFileType.Get(link));
    }

    [Fact]
    public void Names_with_spaces_and_unicode_work()
    {
        Assert.Equal(LocalFileKind.Regular, LocalFileType.Get(Regular("ünï cødé 名前.txt")));
        Assert.Equal(LocalFileKind.NamedPipe, LocalFileType.Get(Fifo("pipe with spaces ✓")));
    }

    // ---- Upload ----

    [Fact]
    public async Task A_fifo_or_device_given_as_the_path_is_refused()
    {
        var service = new UploadService(_drive);

        var fifo = await Assert.ThrowsAsync<UploadTargetException>(() => service.PrepareAsync(Fifo("pipe"), RemotePath.Parse("/Target"), CancellationToken.None));
        var device = await Assert.ThrowsAsync<UploadTargetException>(() => service.PrepareAsync("/dev/null", RemotePath.Parse("/Target"), CancellationToken.None));

        Assert.EndsWith("pipe is a named pipe (FIFO), not a regular file or folder.", fifo.Message);
        Assert.Equal(UploadRefusal.NotARegularFileOrFolder, fifo.Refusal);
        Assert.Equal("/dev/null is a character device, not a regular file or folder.", device.Message);
    }

    [Fact]
    public async Task Special_files_in_a_folder_are_skipped_and_the_rest_is_uploaded()
    {
        Regular("Folder/a.txt");
        Fifo("Folder/pipe");
        UnixSocket("Folder/sock");

        var (exitCode, output) = await WithTimeout(CommandCapture.RunAsync(
            () => UploadCommand.RunAsync(new UploadService(_drive), Path.Join(_local, "Folder"), "/Target", showProgress: false, CancellationToken.None),
            CancellationToken.None));

        Assert.Equal(0, exitCode);
        Assert.Contains($"Skipping {Path.Join(_local, "Folder", "pipe")} (a named pipe (FIFO), not a regular file)", output);
        Assert.Contains($"Skipping {Path.Join(_local, "Folder", "sock")} (a socket, not a regular file)", output);
        Assert.Contains("Uploaded 1 of 1 file(s)", output);
        Assert.Contains("; skipped 2", output);
        Assert.Equal(["a.txt"], _drive.Uploads.Select(u => u.Name));
    }

    [Fact]
    public async Task A_file_replaced_by_a_fifo_after_the_check_is_not_read()
    {
        Regular("Folder/a.txt");
        var swapped = Regular("Folder/b.txt");
        var service = new UploadService(_drive);
        var plan = await service.PlanAsync(await service.PrepareAsync(Path.Join(_local, "Folder"), RemotePath.Parse("/Target"), CancellationToken.None), CancellationToken.None);
        Assert.Equal(2, plan.Files.Count);

        File.Delete(swapped);
        MakeFifo(swapped);

        var result = await WithTimeout(service.ExecuteAsync(plan, new NoObserver(), CancellationToken.None));

        Assert.Equal(1, result.Succeeded);
        Assert.Equal("it is now a named pipe (FIFO), not a regular file; not uploaded", result.Files.Single(f => f.File.Name == "b.txt").Error);
        Assert.Equal(TransferFailureKind.NotARegularFile, result.Files.Single(f => f.File.Name == "b.txt").Failure?.Kind);
        Assert.DoesNotContain(_drive.Uploads, u => u.Name == "b.txt");
    }

    [Fact]
    public async Task A_file_deleted_after_the_check_fails_alone()
    {
        Regular("Folder/a.txt");
        var gone = Regular("Folder/b.txt");
        var service = new UploadService(_drive);
        var plan = await service.PlanAsync(await service.PrepareAsync(Path.Join(_local, "Folder"), RemotePath.Parse("/Target"), CancellationToken.None), CancellationToken.None);

        File.Delete(gone);
        var result = await service.ExecuteAsync(plan, new NoObserver(), CancellationToken.None);

        Assert.Equal("it no longer exists locally", result.Files.Single(f => f.File.Name == "b.txt").Error);
        Assert.Equal(TransferFailureKind.LocalFileMissing, result.Files.Single(f => f.File.Name == "b.txt").Failure?.Kind);
    }

    // ---- Sync ----

    [Fact]
    public void The_sync_scan_leaves_special_files_alone()
    {
        Regular("a.txt");
        Fifo("pipe");
        UnixSocket("sub/sock");

        var snapshot = LocalScanner.Scan(_local, IgnoreRules.Default);

        Assert.Contains("a.txt", snapshot.Items.Keys);
        Assert.DoesNotContain("pipe", snapshot.Items.Keys);
        Assert.DoesNotContain("sub/sock", snapshot.Items.Keys);
        Assert.Contains("pipe", snapshot.ExcludedPaths);
        Assert.Contains("sub/sock", snapshot.ExcludedPaths);
        Assert.Contains("Skipping pipe: a named pipe (FIFO), not a regular file", snapshot.Warnings);
        Assert.Contains("Skipping sub/sock: a socket, not a regular file", snapshot.Warnings);
    }

    // ---- Helpers ----

    private string Regular(string relativePath)
    {
        var path = Path.Join(_local, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "content");
        return path;
    }

    private string Fifo(string relativePath)
    {
        var path = Path.Join(_local, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        MakeFifo(path);
        return path;
    }

    private static void MakeFifo(string path)
    {
        if (MkFifo(path, 0b110_000_000) != 0)
        {
            throw new IOException($"mkfifo {path} failed: {Marshal.GetLastPInvokeError()}");
        }
    }

    private string UnixSocket(string relativePath)
    {
        var path = Path.Join(_local, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Bind(new UnixDomainSocketEndPoint(path));
        _sockets.Add(socket);
        return path;
    }

    private static async Task<T> WithTimeout<T>(Task<T> task)
    {
        var finished = await Task.WhenAny(task, Task.Delay(Timeout));
        Assert.True(finished == task, "Timed out: a special file was probably read.");
        return await task;
    }

    [DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int MkFifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    private sealed class NoObserver : IUploadObserver
    {
        public void FoldersCreated(int count)
        {
        }

        public object? FileStarted(FileToUpload file) => null;

        public void Progress(object? token, long uploadedBytes)
        {
        }

        public void Retrying(FileToUpload file, TimeSpan delay, string reason)
        {
        }

        public void FileFinished(object? token, FileToUpload file, TransferFailure? failure)
        {
        }
    }
}
