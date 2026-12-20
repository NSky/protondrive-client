using System.Security.Cryptography;
using System.Text;
using NSkyLabs.ProtonDrive.Core.Auth;

namespace NSkyLabs.ProtonDrive.Tests;

/// <summary>Saving the session as plain JSON or encrypted, and switching between the two.</summary>
public sealed class SessionStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("protondrive-tests-").FullName;
    private readonly FakeProtector _protector = new();

    [Fact]
    public void Encrypting_replaces_the_plain_file_and_keeps_the_session()
    {
        var store = NewStore();
        store.Save(NewSession("refresh-0"));

        Assert.True(store.SetEncrypted(true));

        Assert.False(File.Exists(store.FilePath));
        Assert.DoesNotContain("refresh-0", File.ReadAllText(store.EncryptedFilePath));
        Assert.Equal("refresh-0", NewStore().Load()!.RefreshToken);
    }

    [Fact]
    public void Decrypting_restores_the_plain_file()
    {
        var store = NewStore();
        store.Save(NewSession("refresh-0"));
        store.SetEncrypted(true);

        Assert.True(store.SetEncrypted(false));

        Assert.False(store.IsEncrypted);
        Assert.Contains("refresh-0", File.ReadAllText(store.FilePath));
        Assert.Equal("refresh-0", NewStore().Load()!.RefreshToken);
    }

    [Fact]
    public void Encryption_stays_on_after_logout_so_the_next_login_is_encrypted()
    {
        var store = NewStore();
        store.SetEncrypted(true);
        store.Save(NewSession("refresh-0"));

        Assert.True(store.Delete());
        Assert.Null(store.Load());
        Assert.True(store.IsEncrypted);

        store.Save(NewSession("refresh-1"));
        Assert.False(File.Exists(store.FilePath));
        Assert.Equal("refresh-1", NewStore().Load()!.RefreshToken);
    }

    [Fact]
    public void An_unchanged_encrypted_file_is_decrypted_only_once()
    {
        var store = NewStore();
        store.SetEncrypted(true);
        store.Save(NewSession("refresh-0"));
        var reader = NewStore();
        var before = _protector.Decryptions;

        reader.Load();
        reader.Load();
        reader.UpdateTokens("session-1", "access-0", "refresh-0");

        Assert.Equal(before + 1, _protector.Decryptions);
    }

    [Fact]
    public void A_change_by_another_process_is_seen()
    {
        var reader = NewStore();
        reader.SetEncrypted(true);
        reader.Save(NewSession("refresh-0"));
        Assert.Equal("refresh-0", reader.Load()!.RefreshToken);

        // Same length and likely the same modification time: only the contents differ.
        NewStore().UpdateTokens("session-1", "access-1", "refresh-1");

        Assert.Equal("refresh-1", reader.Load()!.RefreshToken);
    }

    [Fact]
    public void Each_load_returns_a_separate_object()
    {
        var store = NewStore();
        store.SetEncrypted(true);
        store.Save(NewSession("refresh-0"));

        // AuthService changes the session it holds and then saves through UpdateTokens, which compares with a load.
        var held = store.Load()!;
        held.RefreshToken = "refresh-1";
        store.UpdateTokens(held.SessionId, held.AccessToken, held.RefreshToken);

        Assert.Equal("refresh-1", NewStore().Load()!.RefreshToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_saved_login_is_seen_until_logout_whether_encrypted_or_not(bool encryptsByDefault)
    {
        _protector.EncryptsByDefault = encryptsByDefault;
        var store = NewStore();
        Assert.False(store.HasSavedSession);
        Assert.Equal(encryptsByDefault, store.IsEncrypted);

        store.Save(NewSession("refresh-0"));
        Assert.True(NewStore().HasSavedSession);

        store.Delete();
        Assert.False(NewStore().HasSavedSession);
        Assert.Equal(encryptsByDefault, NewStore().IsEncrypted);
    }

    [Fact]
    public void A_failed_encryption_leaves_the_plain_session_in_place()
    {
        var store = NewStore();
        store.Save(NewSession("refresh-0"));
        _protector.Fail = true;

        Assert.Throws<SessionProtectionException>(() => store.SetEncrypted(true));

        Assert.False(store.IsEncrypted);
        Assert.Equal("refresh-0", store.Load()!.RefreshToken);
    }

    [UnixFact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void A_leftover_temporary_file_does_not_keep_its_permissions()
    {
        var store = NewStore();
        File.WriteAllText(store.FilePath + ".tmp", "old");
        File.SetUnixFileMode(store.FilePath + ".tmp", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        store.Save(NewSession("refresh-0"));

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.FilePath));
    }

    [Fact]
    public void Where_encryption_is_the_default_a_new_login_is_encrypted()
    {
        _protector.EncryptsByDefault = true;
        var store = NewStore();
        Assert.True(store.IsEncrypted);
        Assert.Null(store.Load());

        store.Save(NewSession("refresh-0"));

        Assert.False(File.Exists(store.FilePath));
        Assert.DoesNotContain("refresh-0", File.ReadAllText(store.EncryptedFilePath));
        Assert.Equal("refresh-0", NewStore().Load()!.RefreshToken);
    }

    [Fact]
    public void Where_encryption_is_the_default_but_fails_the_login_is_not_saved()
    {
        _protector.EncryptsByDefault = true;
        _protector.Fail = true;
        var store = NewStore();

        Assert.Throws<SessionProtectionException>(() => store.Save(NewSession("refresh-0")));

        Assert.False(File.Exists(store.EncryptedFilePath));
        Assert.False(File.Exists(store.FilePath));
        Assert.Null(NewStore().Load());
        Assert.True(store.IsEncrypted);

        // Once encryption actually works, a save succeeds and stays encrypted; a later failure is an error too.
        _protector.Fail = false;
        store.Save(NewSession("refresh-1"));
        Assert.True(NewStore().IsEncrypted);

        _protector.Fail = true;
        Assert.Throws<SessionProtectionException>(() => store.Save(NewSession("refresh-2")));
    }

    [Theory]
    [InlineData("systemd 262 (262.2-1-arch)\n+PAM +AUDIT", 262)]
    [InlineData("systemd 256 (256.7-1ubuntu1)", 256)]
    [InlineData("systemd 249 (249.11-0ubuntu3.12)", 249)]
    [InlineData("", 0)]
    [InlineData("something else", 0)]
    public void The_systemd_release_is_read_from_its_version_line(string output, int version) =>
        Assert.Equal(version, SystemdCredentialProtector.ParseVersion(output));

    [Fact]
    public void Where_encryption_is_the_default_turning_it_off_lasts_after_logout()
    {
        _protector.EncryptsByDefault = true;
        var store = NewStore();
        store.Save(NewSession("refresh-0"));

        Assert.True(store.SetEncrypted(false));
        Assert.True(store.Delete());

        Assert.False(store.IsEncrypted);
        Assert.Null(store.Load());
        Assert.False(File.Exists(store.EncryptedFilePath));

        store.Save(NewSession("refresh-1"));
        Assert.Contains("refresh-1", File.ReadAllText(store.FilePath));
    }

    [Fact]
    public void Where_encryption_is_the_default_turning_it_off_without_a_login_lasts()
    {
        _protector.EncryptsByDefault = true;
        var store = NewStore();

        Assert.True(store.SetEncrypted(false));

        Assert.False(NewStore().IsEncrypted);
        Assert.Null(NewStore().Load());
        Assert.True(store.SetEncrypted(true));
        Assert.True(NewStore().IsEncrypted);
    }

    public static bool SystemdCredsIsTheDefault => SystemdCredentialProtector.Instance.EncryptsByDefault;

    [Fact(Skip = "needs systemd-creds from systemd 256 or newer", SkipUnless = nameof(SystemdCredsIsTheDefault))]
    public void With_systemd_256_or_newer_the_session_is_encrypted_with_systemd_creds_by_default()
    {
        var store = new SessionStore(_directory);
        store.Save(NewSession("refresh-0"));

        Assert.True(store.IsEncrypted);
        Assert.False(File.Exists(store.FilePath));
        Assert.DoesNotContain("refresh-0", File.ReadAllText(store.EncryptedFilePath));
        Assert.Equal("refresh-0", new SessionStore(_directory).Load()!.RefreshToken);
    }

    [Fact(Skip = "Windows DPAPI", SkipUnless = nameof(IsWindows))]
    public void On_Windows_the_session_is_encrypted_with_DPAPI_by_default()
    {
        var store = new SessionStore(_directory);
        store.Save(NewSession("refresh-0"));

        Assert.True(store.IsEncrypted);
        Assert.False(File.Exists(store.FilePath));
        Assert.DoesNotContain("refresh-0", File.ReadAllText(store.EncryptedFilePath));
        Assert.Equal("refresh-0", new SessionStore(_directory).Load()!.RefreshToken);
    }

    public static bool IsWindows => OperatingSystem.IsWindows();

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private SessionStore NewStore() => new(_directory, _protector);

    private static StoredSession NewSession(string refreshToken) => new()
    {
        SessionId = "session-1",
        Username = "user",
        UserId = "user-1",
        AccessToken = "access-0",
        RefreshToken = refreshToken,
        Scopes = ["full"],
        PasswordMode = 1,
        KeyPassphrases = [],
    };

    /// <summary>Stands in for systemd-creds or DPAPI: a random prefix (so every encryption differs) and reversible scrambling.</summary>
    private sealed class FakeProtector : ISessionProtector
    {
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("FAKE");

        public bool Fail { get; set; }

        public bool EncryptsByDefault { get; set; }

        public int Decryptions { get; private set; }

        public byte[] Protect(byte[] plaintext)
        {
            if (Fail)
            {
                throw new SessionProtectionException("encryption failed");
            }

            return [.. Magic, .. RandomNumberGenerator.GetBytes(8), .. plaintext.Select(b => (byte)(b ^ 0x5A))];
        }

        public byte[] Unprotect(byte[] ciphertext)
        {
            Decryptions++;
            Assert.True(ciphertext.AsSpan(0, 4).SequenceEqual(Magic));
            return [.. ciphertext.Skip(12).Select(b => (byte)(b ^ 0x5A))];
        }
    }
}
