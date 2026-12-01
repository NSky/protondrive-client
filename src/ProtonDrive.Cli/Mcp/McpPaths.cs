using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace NSkyLabs.ProtonDrive.Cli.Mcp;

/// <summary>A path a tool was given that it may not use. The message is shown to the client.</summary>
internal sealed class McpPathException(string message) : Exception(message);

/// <summary>
/// Turns the paths a client sends into the paths the commands use, and refuses any that would leave the folders
/// the server was started with (<c>--root</c> on Proton Drive, <c>--local-dir</c> on this computer).
/// </summary>
/// <remarks>
/// Remote paths cannot escape: <see cref="RemotePath.Parse"/> resolves <c>..</c> without going above its own root,
/// and that root is then placed under <c>--root</c>. Local paths are checked after resolving symbolic links (and on
/// Windows junctions, short 8.3 names and letter case) in every part that exists, so a link inside the folder that
/// points elsewhere is refused too.
/// </remarks>
internal sealed class McpPaths
{
    private readonly RemotePath _root;
    private readonly string? _localDirectory;

    public McpPaths(string? root, string? localDirectory)
    {
        _root = RemotePath.Parse(root);

        if (localDirectory is not null)
        {
            var full = Path.GetFullPath(localDirectory);
            if (!Directory.Exists(full))
            {
                throw new McpUsageException($"--local-dir {localDirectory}: no such folder.");
            }

            _localDirectory = RealPath(full) ?? full;
            if (IsFileSystemRoot(_localDirectory))
            {
                throw new McpUsageException($"--local-dir cannot be {_localDirectory}: choose a folder for files the server may read and write.");
            }
        }
    }

    /// <summary>The folder in My files that clients see as "/".</summary>
    public RemotePath Root => _root;

    public string? LocalDirectory => _localDirectory;

    /// <summary>The path in My files for <paramref name="path"/>, which is relative to the root.</summary>
    public string Remote(string? path)
    {
        var relative = RemotePath.Parse(path);
        return RemotePath.Parse(string.Join('/', _root.Segments.Concat(relative.Segments))).ToString();
    }

    /// <summary>Like <see cref="Remote"/>, for an item that will be moved, renamed or trashed: never the root itself.</summary>
    public string RemoteItem(string path)
    {
        if (RemotePath.Parse(path).IsRoot)
        {
            throw new McpPathException(_root.IsRoot
                ? "The root of My files cannot be changed."
                : $"\"/\" is the folder this server was started with ({_root}); it cannot be changed here.");
        }

        return Remote(path);
    }

    /// <summary>
    /// The full local path for <paramref name="path"/> (relative to <c>--local-dir</c>, or absolute inside it).
    /// </summary>
    public string Local(string path)
    {
        if (_localDirectory is null)
        {
            throw new McpPathException("This server was started without --local-dir, so it cannot read or write local files.");
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            path = ".";
        }

        var full = Path.GetFullPath(path, _localDirectory);
        var resolved = ResolveExisting(full);

        if (!IsInside(resolved, _localDirectory))
        {
            throw new McpPathException($"{path} is outside the local folder this server may use ({_localDirectory}).");
        }

        return resolved;
    }

    /// <summary>
    /// True if <paramref name="path"/> is <paramref name="folder"/> or inside it. Both are resolved. Windows ignores
    /// letter case, and a path there can still differ in case in the part that does not exist yet.
    /// </summary>
    internal static bool IsInside(string path, string folder)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var separator = Path.DirectorySeparatorChar;
        return string.Equals(path, folder, comparison)
            || path.StartsWith(folder.EndsWith(separator) ? folder : folder + separator, comparison);
    }

    /// <summary>"/", or a drive or share root on Windows such as <c>C:\</c>.</summary>
    private static bool IsFileSystemRoot(string path) => Path.GetPathRoot(path) is { } root
        && string.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase);

    /// <summary>Resolves symbolic links in the longest part of <paramref name="full"/> that exists, keeping the rest.</summary>
    private static string ResolveExisting(string full)
    {
        var existing = IsFileSystemRoot(full) ? full : Path.TrimEndingDirectorySeparator(full);
        var rest = new Stack<string>();

        while (!IsFileSystemRoot(existing) && !Path.Exists(existing) && !IsDanglingLink(existing))
        {
            rest.Push(Path.GetFileName(existing));
            existing = Path.GetDirectoryName(existing) ?? Path.GetPathRoot(full)!;
        }

        // A link that points nowhere could be created later to point anywhere: refuse it like one pointing outside.
        var resolved = RealPath(existing) ?? throw new McpPathException($"{existing} cannot be resolved.");
        return rest.Count == 0 ? resolved : Path.Join(resolved, Path.Join(rest.ToArray()));
    }

    private static bool IsDanglingLink(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget is not null;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// The canonical path of an existing file or folder, with every link resolved, or <see langword="null"/> if it
    /// cannot be resolved (it does not exist, or a link in it points nowhere).
    /// </summary>
    internal static string? RealPath(string path) => OperatingSystem.IsWindows() ? WindowsRealPath(path) : UnixRealPath(path);

    private static string? UnixRealPath(string path)
    {
        var result = NativeRealPath(path, IntPtr.Zero);
        if (result == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUTF8(result);
        }
        finally
        {
            Free(result);
        }
    }

    /// <summary>
    /// Opens the item (following links and junctions) and asks Windows for its final path: the long names, in the
    /// case they are stored, on the drive letter.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static string? WindowsRealPath(string path)
    {
        const uint FileShareAll = 0x1 | 0x2 | 0x4;
        const uint OpenExisting = 3;
        const uint BackupSemantics = 0x02000000; // Needed to open a folder.

        using var handle = CreateFileW(path, 0, FileShareAll, IntPtr.Zero, OpenExisting, BackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return null;
        }

        var buffer = new char[512];
        while (true)
        {
            var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            if (length == 0)
            {
                return null;
            }

            if (length < buffer.Length)
            {
                var final = new string(buffer, 0, (int)length);
                return final.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + final[8..]
                    : final.StartsWith(@"\\?\", StringComparison.Ordinal) ? final[4..]
                    : final;
            }

            buffer = new char[length];
        }
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, char[] path, uint length, uint flags);

    [DllImport("libc", EntryPoint = "realpath", SetLastError = true)]
    private static extern IntPtr NativeRealPath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr resolved);

    [DllImport("libc", EntryPoint = "free")]
    private static extern void Free(IntPtr pointer);
}
