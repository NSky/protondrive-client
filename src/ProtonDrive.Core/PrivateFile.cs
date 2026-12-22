namespace NSkyLabs.ProtonDrive.Core;

/// <summary>Files readable only by the current user (mode <c>0600</c> on Linux and macOS), in a private folder.</summary>
internal static class PrivateFile
{
    private const UnixFileMode PrivateFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>Replaces <paramref name="path"/> with <paramref name="contents"/> in one step: readers see the old or the new file.</summary>
    public static void WriteAtomically(string path, byte[] contents)
    {
        PrivateDirectory.Ensure(Path.GetDirectoryName(path)!);

        // A new file every time: an existing one (left by a crash) would keep whatever permissions it had.
        var tempPath = path + ".tmp";
        File.Delete(tempPath);

        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = PrivateFileMode;
        }

        using (var stream = new FileStream(tempPath, options))
        {
            stream.Write(contents);
        }

        File.Move(tempPath, path, overwrite: true);
    }
}
