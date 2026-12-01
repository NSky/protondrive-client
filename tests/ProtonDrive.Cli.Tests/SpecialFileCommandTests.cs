using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NSkyLabs.ProtonDrive.Cli.Drive;
using NSkyLabs.ProtonDrive.Tests;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;
using NSkyLabs.ProtonDrive.Core.IO;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

/// <summary>
/// Named pipes, sockets and devices, which .NET shows as ordinary files. Every test that could read one has a timeout:
/// reading a FIFO with no writer blocks forever, so a regression hangs instead of failing. Linux and macOS only:
/// Windows has no FIFOs or Unix sockets in the file system.
/// </summary>
[SupportedOSPlatform("linux")]
[SupportedOSPlatform("macos")]
[Collection(ConsoleCollection.Name)]
public sealed class SpecialFileCommandTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private readonly string _local = Directory.CreateTempSubdirectory("protondrive-special-files-").FullName;

    private readonly List<Socket> _sockets = [];

    private readonly FakeDrive _drive = new();

    public SpecialFileCommandTests()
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

    // ---- Upload ----

    [UnixFact]
    public async Task Special_files_in_a_folder_are_skipped_and_the_rest_is_uploaded()
    {
        Regular("Folder/a.txt");
        Fifo("Folder/pipe");
        UnixSocket("Folder/sock");

        var (exitCode, output) = await WithTimeout(ConsoleCapture.RunAsync(
            () => UploadCommand.RunAsync(new DriveFiles(_drive), Path.Join(_local, "Folder"), "/Target", showProgress: false, CancellationToken.None)));

        Assert.Equal(0, exitCode);
        Assert.Contains($"Skipping {Path.Join(_local, "Folder", "pipe")} (a named pipe (FIFO), not a regular file)", output);
        Assert.Contains($"Skipping {Path.Join(_local, "Folder", "sock")} (a socket, not a regular file)", output);
        Assert.Contains("Uploaded 1 of 1 file(s)", output);
        Assert.Contains("; skipped 2", output);
        Assert.Equal(["a.txt"], _drive.Uploads.Select(u => u.Name));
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
}
