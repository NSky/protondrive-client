using System.Security.Cryptography;
using System.Text.Json;
using NSkyLabs.ProtonDrive.Core.IO;

namespace NSkyLabs.ProtonDrive.Core.Auth;

/// <summary>
/// Persists the session in a file readable only by the current user: plain JSON (<c>session.json</c>), or encrypted
/// (<c>session.cred</c>): by default with DPAPI on Windows, with a key in the keychain on macOS and with systemd-creds
/// where systemd 256 or newer is installed (see <see cref="ISessionProtector.EncryptsByDefault"/>), otherwise once the
/// user turns it on.
/// </summary>
/// <remarks>
/// <para>
/// Several processes can use the session at once (a sync service and commands run by hand), so every read and
/// write happens under a cross-process lock (<c>session.lock</c>). Token refreshes are coordinated through the same
/// lock by <see cref="ProtonHttpHandler"/>.
/// </para>
/// <para>
/// Whether <c>session.cred</c> exists is the setting: while it does, every save is encrypted and a leftover
/// <c>session.json</c> is removed. Logging out leaves it empty rather than deleting it, so the next login is
/// encrypted too. Where encryption is the default, the plain file is the setting the other way round: logging out
/// or turning encryption off leaves an empty <c>session.json</c>, and only with neither file is the default used.
/// A new login that the default would encrypt is saved plain if encrypting it fails (systemd-creds is installed but
/// cannot encrypt for this user, say): the login still works, and the plain file is then the setting.
/// Decrypting with systemd-creds is slow (about 1.5 seconds), so the decrypted contents are kept in memory and reused
/// while the encrypted file is unchanged (compared by hash: every encryption gives different bytes).
/// </para>
/// </remarks>
internal sealed class SessionStore(string directory, ISessionProtector? protector = null)
{
    private const UnixFileMode PrivateFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(60);

    private readonly ISessionProtector _protector = protector ?? SessionProtectors.ForThisOS();

    private (byte[] CiphertextHash, byte[] Plaintext)? _decrypted;

    public string FilePath { get; } = Path.Combine(directory, "session.json");

    public string EncryptedFilePath { get; } = Path.Combine(directory, "session.cred");

    private string LockPath { get; } = Path.Combine(directory, "session.lock");

    /// <summary>Whether a login is saved, plain or encrypted. Logging out leaves an empty file, which is no login.</summary>
    public bool HasSavedSession => HasPlainSession() || HasEncryptedSession();

    /// <summary>Whether sessions are saved encrypted (<c>session.cred</c>).</summary>
    public bool IsEncrypted => File.Exists(EncryptedFilePath) || (!File.Exists(FilePath) && _protector.EncryptsByDefault);

    public FileLock AcquireLock() => FileLock.Acquire(LockPath, LockTimeout);

    public Task<FileLock> AcquireLockAsync(CancellationToken cancellationToken) => FileLock.AcquireAsync(LockPath, LockTimeout, cancellationToken);

    public StoredSession? Load()
    {
        using (AcquireLock())
        {
            return LoadWhileLocked();
        }
    }

    public void Save(StoredSession session)
    {
        using (AcquireLock())
        {
            SaveWhileLocked(session);
        }
    }

    /// <summary>Records refreshed tokens, unless the file now belongs to a different session (e.g. a new login).</summary>
    public void UpdateTokens(string sessionId, string accessToken, string refreshToken)
    {
        using (AcquireLock())
        {
            UpdateTokensWhileLocked(sessionId, accessToken, refreshToken);
        }
    }

    /// <summary>Removes the saved session (it does not need to be decrypted). Encryption stays on.</summary>
    public bool Delete()
    {
        using (AcquireLock())
        {
            var existed = HasPlainSession() || HasEncryptedSession();
            if (IsEncrypted)
            {
                File.Delete(FilePath);
                WriteAtomically(EncryptedFilePath, []);
            }
            else
            {
                DeletePlainSession();
            }

            _decrypted = null;
            return existed;
        }
    }

    /// <summary>
    /// Turns encryption on or off and converts the saved session, if there is one. Turning it on checks that the
    /// session can be decrypted again before the plain file is removed.
    /// </summary>
    /// <returns>False when it already was in that state.</returns>
    public bool SetEncrypted(bool encrypted)
    {
        using (AcquireLock())
        {
            if (encrypted == IsEncrypted)
            {
                return false;
            }

            var session = LoadWhileLocked();
            if (encrypted)
            {
                var plaintext = session is null ? [] : Serialize(session);
                var ciphertext = _protector.Protect(plaintext);
                if (!_protector.Unprotect(ciphertext).AsSpan().SequenceEqual(plaintext))
                {
                    throw new SessionProtectionException("The encrypted session did not decrypt to the same contents; it was left unencrypted.");
                }

                WriteAtomically(EncryptedFilePath, session is null ? [] : ciphertext);
                File.Delete(FilePath);
                _decrypted = session is null ? null : (SHA256.HashData(ciphertext), plaintext);
            }
            else
            {
                if (session is not null)
                {
                    WriteAtomically(FilePath, Serialize(session));
                }
                else
                {
                    DeletePlainSession();
                }

                File.Delete(EncryptedFilePath);
                _decrypted = null;
            }

            return true;
        }
    }

    /// <summary>Reads the file; the caller must hold the lock.</summary>
    internal StoredSession? LoadWhileLocked()
    {
        if (IsEncrypted)
        {
            if (!File.Exists(EncryptedFilePath))
            {
                return null;
            }

            var ciphertext = File.ReadAllBytes(EncryptedFilePath);
            if (ciphertext.Length == 0)
            {
                return null;
            }

            var hash = SHA256.HashData(ciphertext);
            if (_decrypted is not { } cached || !cached.CiphertextHash.AsSpan().SequenceEqual(hash))
            {
                cached = (hash, _protector.Unprotect(ciphertext));
                _decrypted = cached;
            }

            // A new object every time: callers change the one they hold.
            return Deserialize(cached.Plaintext);
        }

        if (!HasPlainSession())
        {
            return null;
        }

        return Deserialize(File.ReadAllBytes(FilePath));
    }

    internal void UpdateTokensWhileLocked(string sessionId, string accessToken, string refreshToken)
    {
        var stored = LoadWhileLocked();
        if (stored is null || stored.SessionId != sessionId)
        {
            return;
        }

        if (stored.AccessToken == accessToken && stored.RefreshToken == refreshToken)
        {
            return;
        }

        stored.AccessToken = accessToken;
        stored.RefreshToken = refreshToken;
        SaveWhileLocked(stored);
    }

    /// <summary>Writes the file atomically; the caller must hold the lock.</summary>
    internal void SaveWhileLocked(StoredSession session)
    {
        var plaintext = Serialize(session);
        if (!IsEncrypted)
        {
            WriteAtomically(FilePath, plaintext);
            return;
        }

        byte[] ciphertext;
        if (File.Exists(EncryptedFilePath))
        {
            ciphertext = _protector.Protect(plaintext);
        }
        else
        {
            // The first login encrypted by default: check that it decrypts, and keep it plain if encryption fails.
            try
            {
                ciphertext = _protector.Protect(plaintext);
                if (!_protector.Unprotect(ciphertext).AsSpan().SequenceEqual(plaintext))
                {
                    throw new SessionProtectionException("The encrypted session did not decrypt to the same contents.");
                }
            }
            catch (SessionProtectionException)
            {
                WriteAtomically(FilePath, plaintext);
                return;
            }
        }

        WriteAtomically(EncryptedFilePath, ciphertext);
        _decrypted = (SHA256.HashData(ciphertext), plaintext);

        // Left over if a switch to encryption was interrupted.
        File.Delete(FilePath);
    }

    private bool HasEncryptedSession() => new FileInfo(EncryptedFilePath) is { Exists: true, Length: > 0 };

    private bool HasPlainSession() => new FileInfo(FilePath) is { Exists: true, Length: > 0 };

    /// <summary>Where encryption is the default, an empty plain file keeps it turned off.</summary>
    private void DeletePlainSession()
    {
        if (_protector.EncryptsByDefault)
        {
            WriteAtomically(FilePath, []);
        }
        else
        {
            File.Delete(FilePath);
        }
    }

    private static byte[] Serialize(StoredSession session) => JsonSerializer.SerializeToUtf8Bytes(session, StoredSessionJsonContext.Default.StoredSession);

    private static StoredSession? Deserialize(byte[] json) => JsonSerializer.Deserialize(json, StoredSessionJsonContext.Default.StoredSession);

    private static void WriteAtomically(string path, byte[] contents)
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
