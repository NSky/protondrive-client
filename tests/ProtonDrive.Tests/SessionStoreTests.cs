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
    public void Before_signing_in_encrypting_is_tried_on_test_data()
    {
        _protector.EncryptsByDefault = true;
        var store = NewStore();
        var consent = new FakeConsent();

        Assert.Equal(NewLoginStorage.Encrypted, store.PrepareNewLogin(consent));

        Assert.Equal(1, _protector.Encryptions);
        Assert.Equal(1, _protector.Decryptions);
        Assert.Empty(consent.PlainReasons);
        Assert.False(File.Exists(store.FilePath));
        Assert.False(File.Exists(store.EncryptedFilePath));

        store.SaveNewLogin(NewSession("refresh-0"), NewLoginStorage.Encrypted);
        Assert.DoesNotContain("refresh-0", File.ReadAllText(store.EncryptedFilePath));
        Assert.Equal("refresh-0", NewStore().Load()!.RefreshToken);
    }

    [Fact]
    public void Where_logins_are_saved_plain_nothing_is_tried_or_asked()
    {
        var store = NewStore();

        Assert.Equal(NewLoginStorage.Plain, store.PrepareNewLogin(new FakeConsent()));

        Assert.Equal(0, _protector.Encryptions);
    }

    [Fact]
    public void When_encrypting_does_not_work_a_plain_file_is_used_if_the_user_allows_it()
    {
        _protector.EncryptsByDefault = true;
        _protector.Fail = true;
        var store = NewStore();
        var consent = new FakeConsent { AllowPlain = true };

        Assert.Equal(NewLoginStorage.Plain, store.PrepareNewLogin(consent));
        store.SaveNewLogin(NewSession("refresh-0"), NewLoginStorage.Plain);

        Assert.Equal(["encryption failed"], consent.PlainReasons);
        Assert.False(File.Exists(store.EncryptedFilePath));
        Assert.False(NewStore().IsEncrypted);
        Assert.Equal("refresh-0", NewStore().Load()!.RefreshToken);
    }

    [Fact]
    public void When_encrypting_does_not_work_and_the_user_refuses_a_plain_file_the_login_does_not_start()
    {
        _protector.EncryptsByDefault = true;
        _protector.Fail = true;
        var consent = new FakeConsent { AllowPlain = false };

        Assert.Throws<SessionProtectionException>(() => NewStore().PrepareNewLogin(consent));

        Assert.Single(consent.PlainReasons);
    }

    [Fact]
    public void Without_anyone_to_ask_a_login_that_cannot_be_encrypted_does_not_start()
    {
        _protector.EncryptsByDefault = true;
        _protector.Fail = true;

        Assert.Throws<SessionProtectionException>(() => NewStore().PrepareNewLogin(consent: null));
    }

    [Fact]
    public void Test_data_that_does_not_decrypt_again_counts_as_not_working()
    {
        _protector.EncryptsByDefault = true;
        _protector.Garble = true;
        var consent = new FakeConsent { AllowPlain = false };

        var error = Assert.Throws<SessionProtectionException>(() => NewStore().PrepareNewLogin(consent));

        Assert.Equal("Test data did not decrypt to the same contents.", error.Message);
        Assert.Equal([error.Message], consent.PlainReasons);
    }

    [Fact]
    public void Encryption_turned_on_by_the_user_is_checked_too_and_a_plain_file_turns_it_off()
    {
        var store = NewStore();
        Assert.True(store.SetEncrypted(true));
        _protector.Fail = true;

        Assert.Equal(NewLoginStorage.Plain, store.PrepareNewLogin(new FakeConsent { AllowPlain = true }));
        store.SaveNewLogin(NewSession("refresh-0"), NewLoginStorage.Plain);

        Assert.False(File.Exists(store.EncryptedFilePath));
        Assert.False(NewStore().IsEncrypted);
        Assert.Equal("refresh-0", NewStore().Load()!.RefreshToken);
    }

    [Fact]
    public void An_accepted_encryption_program_is_then_tried_on_test_data()
    {
        _protector.EncryptsByDefault = true;
        _protector.UntrustedProgram = "/home/user/bin/systemd-creds";
        var store = NewStore();
        Assert.True(store.IsEncrypted);
        var consent = new FakeConsent { AcceptProgram = true };

        Assert.Equal(NewLoginStorage.Encrypted, store.PrepareNewLogin(consent));

        Assert.Equal(["/home/user/bin/systemd-creds"], consent.ProgramsAsked);
        Assert.Equal("/home/user/bin/systemd-creds", _protector.Accepted);
        Assert.Equal(1, _protector.Encryptions);
        Assert.Empty(consent.PlainReasons);
    }

    [Fact]
    public void A_refused_encryption_program_means_a_plain_file_and_is_never_run()
    {
        _protector.EncryptsByDefault = true;
        _protector.UntrustedProgram = "/home/user/bin/systemd-creds";
        var store = NewStore();
        var consent = new FakeConsent { AcceptProgram = false };

        Assert.Equal(NewLoginStorage.Plain, store.PrepareNewLogin(consent));
        store.SaveNewLogin(NewSession("refresh-0"), NewLoginStorage.Plain);

        Assert.Single(consent.ProgramsAsked);
        Assert.Empty(consent.PlainReasons);
        Assert.Null(_protector.Accepted);
        Assert.Equal(0, _protector.Encryptions);
        Assert.False(NewStore().IsEncrypted);
        Assert.Equal("refresh-0", NewStore().Load()!.RefreshToken);
    }

    [Fact]
    public void Without_anyone_to_ask_an_untrusted_encryption_program_stops_the_login()
    {
        _protector.EncryptsByDefault = true;
        _protector.UntrustedProgram = "/home/user/bin/systemd-creds";

        var error = Assert.Throws<SessionProtectionException>(() => NewStore().PrepareNewLogin(consent: null));

        Assert.Equal("/home/user/bin/systemd-creds", error.UntrustedProgram);
        Assert.Equal(0, _protector.Encryptions);
    }

    [Fact]
    public void Encrypting_that_fails_after_signing_in_saves_nothing()
    {
        _protector.EncryptsByDefault = true;
        var store = NewStore();
        Assert.Equal(NewLoginStorage.Encrypted, store.PrepareNewLogin(consent: null));
        _protector.Fail = true;

        Assert.Throws<SessionProtectionException>(() => store.SaveNewLogin(NewSession("refresh-0"), NewLoginStorage.Encrypted));

        Assert.False(File.Exists(store.FilePath));
        Assert.False(File.Exists(store.EncryptedFilePath));
    }

    [Fact]
    public void Once_encrypted_a_failed_save_is_an_error()
    {
        _protector.EncryptsByDefault = true;
        var store = NewStore();
        store.SaveNewLogin(NewSession("refresh-0"), NewLoginStorage.Encrypted);

        _protector.Fail = true;

        Assert.Throws<SessionProtectionException>(() => store.Save(NewSession("refresh-1")));
        Assert.True(NewStore().IsEncrypted);
        _protector.Fail = false;
        Assert.Equal("refresh-0", NewStore().Load()!.RefreshToken);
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

    public static bool SystemdCredsIsTheDefault
    {
        get
        {
            var protector = new SystemdCredentialProtector(Path.Join(Path.GetTempPath(), "protondrive-no-config"));
            return protector.Locate() is { Trusted: true } && protector.EncryptsByDefault;
        }
    }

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

        /// <summary>Decrypting gives something else than was encrypted.</summary>
        public bool Garble { get; set; }

        public bool EncryptsByDefault { get; set; }

        public string? UntrustedProgram { get; set; }

        public string? Accepted { get; private set; }

        public int Encryptions { get; private set; }

        public int Decryptions { get; private set; }

        public void AcceptProgram(string path)
        {
            Accepted = path;
            UntrustedProgram = null;
        }

        public byte[] Protect(byte[] plaintext)
        {
            if (UntrustedProgram is not null)
            {
                throw new SessionProtectionException("untrusted") { UntrustedProgram = UntrustedProgram };
            }

            if (Fail)
            {
                throw new SessionProtectionException("encryption failed");
            }

            Encryptions++;
            return [.. Magic, .. RandomNumberGenerator.GetBytes(8), .. plaintext.Select(b => (byte)(b ^ 0x5A))];
        }

        public byte[] Unprotect(byte[] ciphertext)
        {
            Decryptions++;
            Assert.True(ciphertext.AsSpan(0, 4).SequenceEqual(Magic));
            return Garble ? [1, 2, 3] : [.. ciphertext.Skip(12).Select(b => (byte)(b ^ 0x5A))];
        }
    }

    /// <summary>Answers the login storage questions as set, and records them.</summary>
    private sealed class FakeConsent : ILoginStorageConsent
    {
        public bool AcceptProgram { get; init; }

        public bool AllowPlain { get; init; }

        public List<string> ProgramsAsked { get; } = [];

        public List<string> PlainReasons { get; } = [];

        public bool AcceptEncryptionProgram(string path)
        {
            ProgramsAsked.Add(path);
            return AcceptProgram;
        }

        public bool AllowUnencryptedLogin(string reason)
        {
            PlainReasons.Add(reason);
            return AllowPlain;
        }
    }
}
