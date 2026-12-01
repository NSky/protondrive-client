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

    /// <summary>The type could not be read (no permission on a parent folder, an unexpected error, or an OS this does not know).</summary>
    Unknown,
}

/// <summary>
/// The real type of a local file system entry, from the operating system. Symbolic links are not followed.
/// </summary>
/// <remarks>
/// <para>.NET shows named pipes (FIFOs), sockets and devices as ordinary files: <see cref="FileInfo"/> reports them
/// with <see cref="FileAttributes.Normal"/> and a length of 0, and <see cref="FileAttributes.Device"/> is never set
/// on Linux or macOS. Reading one can block forever (a FIFO with no writer) or never end (<c>/dev/zero</c>), so
/// anything that reads local files to upload them must check here first.</para>
/// <para>How the type is read depends on the OS:</para>
/// <list type="bullet">
/// <item><b>Linux:</b> <c>statx</c>, whose structure has the same layout on every architecture (unlike <c>stat</c>).</item>
/// <item><b>macOS:</b> <c>lstat</c>. On x64 that is the <c>lstat$INODE64</c> variant, the one Apple silicon only
/// has, so the structure (and <c>st_mode</c> at offset 4) is the same on both.</item>
/// <item><b>Windows:</b> the file attributes. FIFOs, sockets and devices do not appear in ordinary folders there,
/// so only links, folders and the device attribute need telling apart.</item>
/// </list>
/// <para>On any other OS the type is <see cref="LocalFileKind.Unknown"/>, which callers treat as "not a regular
/// file": nothing is read.</para>
/// </remarks>
internal static class LocalFileType
{
    private const int ENOENT = 2;
    private const int ENOTDIR = 20;

    public static LocalFileKind Get(string path)
    {
        if (OperatingSystem.IsLinux())
        {
            return Linux.Get(path);
        }

        if (OperatingSystem.IsMacOS())
        {
            return MacOS.Get(path);
        }

        if (OperatingSystem.IsWindows())
        {
            return GetOnWindows(path);
        }

        return LocalFileKind.Unknown;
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

    /// <summary>The type bits of a Unix <c>st_mode</c>, which Linux and macOS share.</summary>
    private static LocalFileKind FromUnixMode(ushort mode) => (mode & 0xF000) switch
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

    private static LocalFileKind FromUnixError() =>
        Marshal.GetLastPInvokeError() is ENOENT or ENOTDIR ? LocalFileKind.Missing : LocalFileKind.Unknown;

    private static LocalFileKind GetOnWindows(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return LocalFileKind.Missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return LocalFileKind.Unknown;
        }

        var isDirectory = attributes.HasFlag(FileAttributes.Directory);

        // Other reparse points (cloud placeholders such as OneDrive's, deduplicated files) are no links: only an
        // entry with a link target is one.
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            FileSystemInfo entry = isDirectory ? new DirectoryInfo(path) : new FileInfo(path);
            if (entry.LinkTarget is not null)
            {
                return LocalFileKind.SymbolicLink;
            }
        }

        if (isDirectory)
        {
            return LocalFileKind.Directory;
        }

        return attributes.HasFlag(FileAttributes.Device) ? LocalFileKind.CharacterDevice : LocalFileKind.Regular;
    }

    private static class Linux
    {
        private const int AtFdCwd = -100;
        private const int AtSymlinkNoFollow = 0x100;
        private const uint StatxType = 0x1;
        private const int StatxModeOffset = 28;
        private const int StatxSize = 256;

        public static LocalFileKind Get(string path)
        {
            var buffer = new byte[StatxSize];
            return Statx(AtFdCwd, path, AtSymlinkNoFollow, StatxType, buffer) == 0
                ? FromUnixMode(BitConverter.ToUInt16(buffer, StatxModeOffset))
                : FromUnixError();
        }

        [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
        private static extern int Statx(int dirfd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, [Out] byte[] statxbuf);
    }

    private static class MacOS
    {
        private const string LibSystem = "/usr/lib/libSystem.dylib";

        // struct stat with 64-bit inodes: dev_t st_dev (4 bytes), then mode_t st_mode (2 bytes). It is 144 bytes.
        private const int StatModeOffset = 4;
        private const int StatSize = 256;

        public static LocalFileKind Get(string path)
        {
            var buffer = new byte[StatSize];
            var result = RuntimeInformation.ProcessArchitecture == Architecture.X64
                ? LstatInode64(path, buffer)
                : Lstat(path, buffer);

            return result == 0 ? FromUnixMode(BitConverter.ToUInt16(buffer, StatModeOffset)) : FromUnixError();
        }

        [DllImport(LibSystem, EntryPoint = "lstat", SetLastError = true)]
        private static extern int Lstat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [Out] byte[] statbuf);

        [DllImport(LibSystem, EntryPoint = "lstat$INODE64", SetLastError = true)]
        private static extern int LstatInode64([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [Out] byte[] statbuf);
    }
}
