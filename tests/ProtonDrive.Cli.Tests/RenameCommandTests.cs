using NSkyLabs.ProtonDrive.Cli.Drive;
using NSkyLabs.ProtonDrive.Core.Drive;
using NSkyLabs.ProtonDrive.Core.Files;

namespace NSkyLabs.ProtonDrive.Sync.Tests;

public sealed class RenameCommandTests
{
    [Theory]
    [InlineData("report-final.pdf")]
    [InlineData("-starts-with-a-dash")]
    [InlineData(".hidden")]
    [InlineData("name with spaces")]
    [InlineData("Ünïcødé 名前")]
    public void Ordinary_names_are_accepted(string name)
    {
        Assert.Null(RenameCommand.CheckName(name));
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("   ", "empty")]
    [InlineData("a/b", "'/'")]
    [InlineData(".", "cannot be used")]
    [InlineData("..", "cannot be used")]
    [InlineData("line\nbreak", "control characters")]
    public void Names_that_would_move_the_item_or_are_invalid_are_refused(string name, string reason)
    {
        Assert.Contains(reason, RenameCommand.CheckName(name));
    }

    [Theory]
    [InlineData("/Docs/old.txt", "new.txt", "/Docs/new.txt")]
    [InlineData("/old.txt", "new.txt", "/new.txt")]
    [InlineData("Docs/2024/Photos", "Pictures", "/Docs/2024/Pictures")]
    public void The_new_path_keeps_the_parent_folder(string path, string newName, string expected)
    {
        Assert.Equal(expected, RenameCommand.NewPath(RemotePath.Parse(path), newName).ToString());
    }

    [Fact]
    public void Rename_mode_never_moves_into_an_existing_folder()
    {
        Assert.True(MoveMode.Rename.DestinationIsNewPath);
        Assert.False(MoveMode.Move.DestinationIsNewPath);
        Assert.Equal("Renamed", MoveMode.Rename.PastCapitalized);
    }
}
