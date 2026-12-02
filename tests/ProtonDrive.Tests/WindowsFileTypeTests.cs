using NSkyLabs.ProtonDrive.Core.IO;

namespace NSkyLabs.ProtonDrive.Tests;

/// <summary>
/// <see cref="LocalFileType"/> on Windows, where it reads file attributes. Skipped on other systems; Linux and macOS
/// are covered by <see cref="SpecialFileTests"/>. Creating symbolic links needs administrator rights or Developer Mode.
/// </summary>
public sealed class WindowsFileTypeTests : IDisposable
{
    private const string OnlyOnWindows = "Windows file attributes";

    private readonly string _local = Directory.CreateTempSubdirectory("protondrive-file-types-").FullName;

    public static bool IsWindows => OperatingSystem.IsWindows();

    public void Dispose() => Directory.Delete(_local, recursive: true);

    [Fact(Skip = OnlyOnWindows, SkipUnless = nameof(IsWindows))]
    public void Files_folders_and_missing_paths_are_recognized()
    {
        var file = Path.Join(_local, "a.txt");
        File.WriteAllText(file, "content");
        var folder = Directory.CreateDirectory(Path.Join(_local, "dir")).FullName;

        Assert.Equal(LocalFileKind.Regular, LocalFileType.Get(file));
        Assert.Equal(LocalFileKind.Directory, LocalFileType.Get(folder));
        Assert.Equal(LocalFileKind.Missing, LocalFileType.Get(Path.Join(_local, "nope")));
        Assert.Equal(LocalFileKind.Missing, LocalFileType.Get(Path.Join(_local, "no-folder", "nope")));
    }

    [Fact(Skip = OnlyOnWindows, SkipUnless = nameof(IsWindows))]
    public void Links_to_files_and_folders_are_links()
    {
        var file = Path.Join(_local, "a.txt");
        File.WriteAllText(file, "content");
        var folder = Directory.CreateDirectory(Path.Join(_local, "dir")).FullName;

        var fileLink = Path.Join(_local, "file-link");
        File.CreateSymbolicLink(fileLink, file);
        var folderLink = Path.Join(_local, "folder-link");
        Directory.CreateSymbolicLink(folderLink, folder);

        Assert.Equal(LocalFileKind.SymbolicLink, LocalFileType.Get(fileLink));
        Assert.Equal(LocalFileKind.SymbolicLink, LocalFileType.Get(folderLink));
    }

    [Fact(Skip = OnlyOnWindows, SkipUnless = nameof(IsWindows))]
    public void A_link_to_something_missing_is_still_a_link()
    {
        var link = Path.Join(_local, "dangling");
        File.CreateSymbolicLink(link, Path.Join(_local, "gone.txt"));

        Assert.Equal(LocalFileKind.SymbolicLink, LocalFileType.Get(link));
    }

    [Fact(Skip = OnlyOnWindows, SkipUnless = nameof(IsWindows))]
    public void Unicode_names_work()
    {
        var file = Path.Join(_local, "ünï cødé 名前.txt");
        File.WriteAllText(file, "content");

        Assert.Equal(LocalFileKind.Regular, LocalFileType.Get(file));
    }
}
