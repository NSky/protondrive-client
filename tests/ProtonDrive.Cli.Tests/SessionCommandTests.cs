using NSkyLabs.ProtonDrive.Core.Auth;
using NSkyLabs.ProtonDrive.Cli.Session;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

public sealed class SessionCommandTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("protondrive-session-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Status_says_when_no_login_is_saved_and_where_the_next_one_goes()
    {
        var store = new SessionStore(_directory);

        var status = SessionCommand.Describe(store);

        Assert.StartsWith("No saved login. Logging in saves it ", status, StringComparison.Ordinal);
        Assert.EndsWith(store.IsEncrypted ? store.EncryptedFilePath : store.FilePath, status, StringComparison.Ordinal);
    }

    [Fact]
    public void Status_describes_a_saved_plain_login()
    {
        var store = new SessionStore(_directory);
        store.SetEncrypted(false);
        File.WriteAllText(store.FilePath, "{}");

        Assert.StartsWith("Plain file, readable only by you", SessionCommand.Describe(store), StringComparison.Ordinal);
    }
}
