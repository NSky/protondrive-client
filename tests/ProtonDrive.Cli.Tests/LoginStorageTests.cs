using NSkyLabs.ProtonDrive.Cli.Session;
using NSkyLabs.ProtonDrive.Cli.Terminal;
using NSkyLabs.ProtonDrive.Core.Auth;

namespace NSkyLabs.ProtonDrive.Cli.Tests;

/// <summary>
/// How a login is saved when it cannot be saved encrypted as planned: accepting a systemd-creds found outside the
/// system folders, and what <c>login</c> says when the login was not saved.
/// </summary>
[Collection(ConsoleCollection.Name)]
public sealed class LoginStorageTests : IDisposable
{
    private const string Program = "/home/user/bin/systemd-creds";

    private readonly string _directory = Directory.CreateTempSubdirectory("protondrive-login-storage-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task Encrypt_asks_to_accept_an_untrusted_systemd_creds_and_then_encrypts()
    {
        var protector = new UntrustedProtector();
        var store = new SessionStore(_directory, protector);
        Assert.True(store.SetEncrypted(false));
        var asked = new List<string>();

        var (exitCode, output) = await Run(store, ["encrypt"], Answer("y", asked));

        Assert.Equal(0, exitCode);
        Assert.Equal(["Use it to encrypt your login? [y/N] "], asked);
        Assert.Contains($"was found only at {Program}", output, StringComparison.Ordinal);
        Assert.Contains("/usr/bin, /bin, /run/current-system/sw/bin", output, StringComparison.Ordinal);
        Assert.Equal(Program, protector.Accepted);
        Assert.True(store.IsEncrypted);
    }

    [Fact]
    public async Task Encrypt_refused_changes_nothing()
    {
        var protector = new UntrustedProtector();
        var store = new SessionStore(_directory, protector);
        Assert.True(store.SetEncrypted(false));

        var (exitCode, output) = await Run(store, ["encrypt"], Answer("n"));

        Assert.Equal(1, exitCode);
        Assert.EndsWith("Nothing changed.", output, StringComparison.Ordinal);
        Assert.Null(protector.Accepted);
        Assert.False(store.IsEncrypted);
    }

    [Fact]
    public async Task Encrypt_without_a_terminal_does_not_accept()
    {
        var protector = new UntrustedProtector();
        var store = new SessionStore(_directory, protector);

        var (exitCode, output) = await Run(store, ["encrypt"], new Confirmation(CanAsk: false, _ => throw new InvalidOperationException("asked")));

        Assert.Equal(2, exitCode);
        Assert.Contains("Not asking without a terminal", output, StringComparison.Ordinal);
        Assert.Null(protector.Accepted);
    }

    [Fact]
    public async Task Status_points_at_an_untrusted_systemd_creds()
    {
        var store = new SessionStore(_directory, new UntrustedProtector());

        var (exitCode, output) = await Run(store, ["status"], Answer("n"));

        Assert.Equal(0, exitCode);
        Assert.Contains($"systemd-creds was found only at {Program}, outside the system folders", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_login_the_user_would_not_save_plain_says_so()
    {
        var text = LoginStorageConsent.DescribeNotSaved(new SessionProtectionException("encryption failed"), declinedPlainFile: true);

        Assert.Equal("Not logged in: you chose not to save the login as a plain file.", text);
    }

    [Fact]
    public void A_login_that_could_not_ask_says_how_to_choose()
    {
        var failed = LoginStorageConsent.DescribeNotSaved(new SessionProtectionException("encryption failed"), declinedPlainFile: false);
        var untrusted = LoginStorageConsent.DescribeNotSaved(new SessionProtectionException("untrusted") { UntrustedProgram = Program }, declinedPlainFile: false);

        Assert.StartsWith("Error: encryption failed" + Environment.NewLine + "Not logged in.", failed, StringComparison.Ordinal);
        Assert.Contains("session decrypt", failed, StringComparison.Ordinal);
        Assert.Contains("session encrypt", untrusted, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Asking_to_save_plain_warns_and_records_a_no()
    {
        var consent = new LoginStorageConsent(Answer("n"));

        var (allowed, output) = await ConsoleCapture.RunAsync(() => Task.FromResult(consent.AllowUnencryptedLogin("the keychain is locked") ? 1 : 0));

        Assert.Equal(0, allowed);
        Assert.True(consent.DeclinedPlainFile);
        Assert.Contains("Your login cannot be encrypted: the keychain is locked", output, StringComparison.Ordinal);
        Assert.Contains("can use your Proton account", output, StringComparison.Ordinal);
    }

    private static Confirmation Answer(string answer, List<string>? asked = null) =>
        new(CanAsk: true, question =>
        {
            asked?.Add(question);
            return answer;
        });

    private static Task<(int ExitCode, string Output)> Run(SessionStore store, string[] args, Confirmation confirmation) =>
        ConsoleCapture.RunAsync(() => Task.FromResult(SessionCommand.Run(args, store, confirmation)));

    /// <summary>Like systemd-creds found only outside the system folders: refuses to run until accepted.</summary>
    private sealed class UntrustedProtector : ISessionProtector
    {
        public string? Accepted { get; private set; }

        public bool EncryptsByDefault => true;

        public string? UntrustedProgram => Accepted is null ? Program : null;

        public void AcceptProgram(string path) => Accepted = path;

        public byte[] Protect(byte[] plaintext) => Accepted is null
            ? throw new SessionProtectionException("untrusted") { UntrustedProgram = Program }
            : [.. plaintext.Reverse()];

        public byte[] Unprotect(byte[] ciphertext) => [.. ciphertext.Reverse()];
    }
}
