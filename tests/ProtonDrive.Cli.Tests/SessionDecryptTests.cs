using NSkyLabs.ProtonDrive.Cli.Session;
using NSkyLabs.ProtonDrive.Cli.Terminal;
using NSkyLabs.ProtonDrive.Core.Auth;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

/// <summary><c>session decrypt</c> warns and asks before it stores the login unencrypted.</summary>
[Collection(ConsoleCollection.Name)]
public sealed class SessionDecryptTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("protondrive-decrypt-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("y")]
    [InlineData("YES")]
    public async Task Yes_decrypts_after_the_warning(string answer)
    {
        var store = EncryptedStoreWithLogin();
        var asked = new List<string>();

        var (exitCode, output) = await Run(store, ["decrypt"], Answer(answer, asked));

        Assert.Equal(0, exitCode);
        Assert.Equal(["Decrypt the saved login? [y/N] "], asked);
        Assert.Contains("Warning: this saves your login as a plain, unencrypted file", output, StringComparison.Ordinal);
        Assert.Contains("The session is now a plain file", output, StringComparison.Ordinal);
        Assert.False(store.IsEncrypted);
        Assert.True(File.Exists(store.FilePath));
    }

    [Theory]
    [InlineData("n")]
    [InlineData("")]
    [InlineData("maybe")]
    public async Task Anything_but_yes_changes_nothing(string answer)
    {
        var store = EncryptedStoreWithLogin();

        var (exitCode, output) = await Run(store, ["decrypt"], Answer(answer));

        Assert.Equal(1, exitCode);
        Assert.EndsWith("Nothing changed: the session stays encrypted.", output, StringComparison.Ordinal);
        Assert.True(store.IsEncrypted);
        Assert.False(File.Exists(store.FilePath));
    }

    [Theory]
    [InlineData("--yes")]
    [InlineData("-y")]
    public async Task Yes_option_decrypts_without_asking(string option)
    {
        var store = EncryptedStoreWithLogin();

        var (exitCode, output) = await Run(store, ["decrypt", option], NeverAsked);

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("Warning", output, StringComparison.Ordinal);
        Assert.False(store.IsEncrypted);
    }

    [Fact]
    public async Task Without_a_terminal_it_needs_the_yes_option()
    {
        var store = EncryptedStoreWithLogin();

        var (exitCode, output) = await Run(store, ["decrypt"], new Confirmation(CanAsk: false, _ => throw new InvalidOperationException("asked")));

        Assert.Equal(2, exitCode);
        Assert.Equal("Not asking for confirmation without a terminal: add --yes to decrypt the session.", output);
        Assert.True(store.IsEncrypted);
    }

    [Fact]
    public async Task Without_a_saved_login_it_asks_about_later_logins()
    {
        var store = new SessionStore(_directory, new ReversingProtector());
        var asked = new List<string>();

        var (exitCode, output) = await Run(store, ["decrypt"], Answer("y", asked));

        Assert.Equal(0, exitCode);
        Assert.Equal(["Turn off encryption for later logins? [y/N] "], asked);
        Assert.Contains("Warning: later logins will be saved as a plain, unencrypted file", output, StringComparison.Ordinal);
        Assert.False(store.IsEncrypted);
    }

    [Fact]
    public async Task A_plain_session_is_not_asked_about()
    {
        var store = new SessionStore(_directory, new ReversingProtector());
        store.SetEncrypted(false);

        var (exitCode, output) = await Run(store, ["decrypt"], NeverAsked);

        Assert.Equal(0, exitCode);
        Assert.Equal("The session is not encrypted.", output);
    }

    [Theory]
    [InlineData("encrypt", "--yes")]
    [InlineData("status", "-y")]
    [InlineData("decrypt", "--force")]
    public async Task Other_options_show_the_usage(string command, string option)
    {
        var store = EncryptedStoreWithLogin();

        var (exitCode, output) = await Run(store, [command, option], NeverAsked);

        Assert.Equal(2, exitCode);
        Assert.StartsWith("Usage:", output, StringComparison.Ordinal);
        Assert.True(store.IsEncrypted);
    }

    private static readonly Confirmation NeverAsked = new(CanAsk: true, _ => throw new InvalidOperationException("asked"));

    private static Confirmation Answer(string answer, List<string>? asked = null) =>
        new(CanAsk: true, question =>
        {
            asked?.Add(question);
            return answer;
        });

    private static Task<(int ExitCode, string Output)> Run(SessionStore store, string[] args, Confirmation confirmation) =>
        ConsoleCapture.RunAsync(() => Task.FromResult(SessionCommand.Run(args, store, confirmation)));

    private SessionStore EncryptedStoreWithLogin()
    {
        var store = new SessionStore(_directory, new ReversingProtector());
        store.Save(new StoredSession
        {
            SessionId = "session-1",
            Username = "user",
            UserId = "user-1",
            AccessToken = "access-0",
            RefreshToken = "refresh-0",
            Scopes = ["full"],
            PasswordMode = 1,
            KeyPassphrases = [],
        });
        Assert.True(store.IsEncrypted);
        return store;
    }

    /// <summary>Stands in for systemd-creds or DPAPI, encrypting by default like them.</summary>
    private sealed class ReversingProtector : ISessionProtector
    {
        public bool EncryptsByDefault => true;

        public byte[] Protect(byte[] plaintext) => plaintext.Reverse().ToArray();

        public byte[] Unprotect(byte[] ciphertext) => ciphertext.Reverse().ToArray();
    }
}
