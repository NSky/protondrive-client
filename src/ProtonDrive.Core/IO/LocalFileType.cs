using System.Runtime.InteropServices;

namespace NSkyLabs.ProtonDrive.Core.IO;

internal enum LocalFileKind
{
    Regular,
    Directory,
    SymbolicLink,
    NamedPipe,
    Socket,
    CharacterDevice,
    BlockDevice,

    /// <summary>The path does not exist (any more).</summary>
    Missing,

    /// <summary>The type could not be read (no permission on a parent folder, or an unexpected error).</summary>
    Unknown,
}

/// <summary>
/// The real type of a local file system entry, from the kernel.
/// </summary>
/// <remarks>
/// <para>.NET shows named pipes (FIFOs), sockets and devices as ordinary files: <see cref="FileInfo"/> reports them
/// with <see cref="FileAttributes.Normal"/> and a length of 0, and <see cref="FileAttributes.Device"/> is never set
/// on Linux. Reading one can block forever (a FIFO with no writer) or never end (<c>/dev/zero</c>), so anything that
/// reads local files to upload them must check here first.</para>
/// <para>This uses <c>statx</c>, whose structure has the same layout on every architecture (unlike <c>stat</c>), and
/// does not follow symbolic links.</para>
/// </remarks>
internal static class LocalFileType
{
    private const int AtFdCwd = -100;
    private const int AtSymlinkNoFollow = 0x100;
    private const uint StatxType = 0x1;
    private const int StatxModeOffset = 28;
    private const int StatxSize = 256;
    private const int ENOENT = 2;
    private const int ENOTDIR = 20;

    public static LocalFileKind Get(string path)
    {
        var buffer = new byte[StatxSize];
        if (Statx(AtFdCwd, path, AtSymlinkNoFollow, StatxType, buffer) != 0)
        {
            return Marshal.GetLastPInvokeError() is ENOENT or ENOTDIR ? LocalFileKind.Missing : LocalFileKind.Unknown;
        }

        var mode = BitConverter.ToUInt16(buffer, StatxModeOffset);
        return (mode & 0xF000) switch
        {
            0x8000 => LocalFileKind.Regular,
            0x4000 => LocalFileKind.Directory,
            0xA000 => LocalFileKind.SymbolicLink,
            0x1000 => LocalFileKind.NamedPipe,
            0xC000 => LocalFileKind.Socket,
            0x2000 => LocalFileKind.CharacterDevice,
            0x6000 => LocalFileKind.BlockDevice,
            _ => LocalFileKind.Unknown,
        };
    }

    public static bool IsRegularFile(string path) => Get(path) == LocalFileKind.Regular;

    /// <summary>A few words for messages, such as "a named pipe (FIFO)".</summary>
    public static string Describe(LocalFileKind kind) => kind switch
    {
        LocalFileKind.Regular => "a regular file",
        LocalFileKind.Directory => "a folder",
        LocalFileKind.SymbolicLink => "a symbolic link",
        LocalFileKind.NamedPipe => "a named pipe (FIFO)",
        LocalFileKind.Socket => "a socket",
        LocalFileKind.CharacterDevice => "a character device",
        LocalFileKind.BlockDevice => "a block device",
        LocalFileKind.Missing => "missing",
        _ => "of an unknown type",
    };

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int dirfd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, [Out] byte[] statxbuf);
}
