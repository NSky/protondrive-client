using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace NSkyLabs.ProtonDrive.Core.Auth;

/// <summary>Where <see cref="KeychainProtector"/> keeps its key.</summary>
internal interface ISessionKeyStore
{
    /// <summary>The stored key, or null if there is none yet.</summary>
    byte[]? Find();

    /// <summary>Stores a new key. Another process may store one at the same moment; <see cref="Find"/> says which won.</summary>
    void Add(byte[] key);
}

/// <summary>
/// Encrypts with AES-256-GCM, under a random key kept in the user's macOS login keychain: a copy of the file (a backup,
/// a stolen disk, a pasted file) is useless without that keychain, which macOS unlocks with the user's login.
/// </summary>
/// <remarks>
/// Like the other protectors, it protects copies of the file, not the running account: programs running as the same
/// user can read the key while the keychain is unlocked. One key serves every saved session of the user; logging out
/// leaves it in the keychain for the next login.
/// </remarks>
internal sealed class KeychainProtector(ISessionKeyStore keys) : ISessionProtector
{
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <summary>Starts the file, so another format (or a file from another protector) is recognised.</summary>
    private static readonly byte[] Magic = "PDK1"u8.ToArray();

    public static KeychainProtector Instance { get; } = new(new MacKeychain());

    /// <summary>The keychain needs no setup, so new logins are encrypted unless the user turned it off.</summary>
    public bool EncryptsByDefault => true;

    public byte[] Protect(byte[] plaintext)
    {
        var key = keys.Find();
        if (key is null)
        {
            var created = RandomNumberGenerator.GetBytes(KeySize);
            try
            {
                keys.Add(created);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(created);
            }

            key = keys.Find() ?? throw new SessionProtectionException("The key stored in the macOS keychain could not be read back.");
        }

        try
        {
            CheckSize(key);
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var tag = new byte[TagSize];
            var ciphertext = new byte[plaintext.Length];
            using (var aes = new AesGcm(key, TagSize))
            {
                aes.Encrypt(nonce, plaintext, ciphertext, tag, Magic);
            }

            return [.. Magic, .. nonce, .. tag, .. ciphertext];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public byte[] Unprotect(byte[] ciphertext)
    {
        if (ciphertext.Length < Magic.Length + NonceSize + TagSize || !ciphertext.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw new SessionProtectionException("The encrypted session is not in the macOS keychain format.");
        }

        var key = keys.Find() ?? throw new SessionProtectionException(
            "The key of the encrypted session is not in the macOS keychain (it was deleted, or this is another user or computer).");
        try
        {
            CheckSize(key);
            var nonce = ciphertext.AsSpan(Magic.Length, NonceSize);
            var tag = ciphertext.AsSpan(Magic.Length + NonceSize, TagSize);
            var body = ciphertext.AsSpan(Magic.Length + NonceSize + TagSize);
            var plaintext = new byte[body.Length];
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, body, tag, plaintext, Magic);
            return plaintext;
        }
        catch (AuthenticationTagMismatchException ex)
        {
            throw new SessionProtectionException(
                "The session could not be decrypted with the key in the macOS keychain: the file was changed, or the key was replaced.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static void CheckSize(byte[] key)
    {
        if (key.Length != KeySize)
        {
            throw new SessionProtectionException("The session key in the macOS keychain has the wrong size.");
        }
    }
}

/// <summary>
/// The key as a generic password in the login keychain, read and written through Apple's <c>/usr/bin/security</c>.
/// </summary>
/// <remarks>
/// Going through <c>security</c> keeps the item's access list on that Apple program, so a new version of protondrive (a
/// new ad hoc signature) reads it without a "wants to use your keychain" prompt, also in the background. The key never
/// appears on a command line: it is added through <c>security -i</c>, which reads its command from standard input, and
/// read back with <c>find-generic-password -w</c>, which prints it. Over SSH the login keychain is usually locked;
/// then reading fails with the keychain's own message.
/// </remarks>
internal sealed class MacKeychain : ISessionKeyStore
{
    internal const string Service = "io.github.nsky.protondrive";
    internal const string Account = "session-key";
    private const string Label = "protondrive-session-key";
    private const string Program = "/usr/bin/security";

    /// <summary><c>errSecItemNotFound</c>, as <c>security</c>'s exit code.</summary>
    private const int ItemNotFound = 44;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public byte[]? Find()
    {
        var (exitCode, output, error) = Run(["find-generic-password", "-s", Service, "-a", Account, "-w"], stdin: null);
        if (exitCode == ItemNotFound)
        {
            return null;
        }

        if (exitCode != 0)
        {
            throw new SessionProtectionException($"The macOS keychain could not be read: {Describe(error, exitCode)}{LockedHint(error)}");
        }

        try
        {
            return Convert.FromHexString(output.Trim());
        }
        catch (FormatException ex)
        {
            throw new SessionProtectionException("The session key in the macOS keychain is not in the expected format.", ex);
        }
    }

    public void Add(byte[] key)
    {
        var command = AddCommand(key);
        var (exitCode, _, error) = Run(["-i"], Encoding.ASCII.GetBytes(command));

        // In interactive mode the exit code does not always say whether the command worked: Find, which follows, does.
        if (exitCode != 0 && error.Length > 0)
        {
            throw new SessionProtectionException($"The key could not be stored in the macOS keychain: {Describe(error, exitCode)}{LockedHint(error)}");
        }
    }

    /// <summary>What <c>security -i</c> reads: no value in it needs quoting (hex, and fixed names without spaces).</summary>
    internal static string AddCommand(byte[] key) =>
        $"add-generic-password -s {Service} -a {Account} -l {Label} -w {Convert.ToHexString(key)}\n";

    private static string Describe(string error, int exitCode) =>
        error.Trim() is { Length: > 0 } message ? message : $"exit code {exitCode}";

    private static string LockedHint(string error) =>
        error.Contains("interaction is not allowed", StringComparison.OrdinalIgnoreCase)
            ? ". The keychain is locked, as it is when you are signed in only over SSH: log in to the Mac, or run 'security unlock-keychain'."
            : string.Empty;

    private static (int ExitCode, string Output, string Error) Run(string[] args, byte[]? stdin)
    {
        var startInfo = new ProcessStartInfo(Program)
        {
            RedirectStandardInput = stdin is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        Process process;
        try
        {
            process = Process.Start(startInfo) ?? throw new SessionProtectionException($"Could not start {Program}.");
        }
        catch (Win32Exception ex)
        {
            throw new SessionProtectionException($"{Program} was not found; encrypting the session with the keychain needs macOS.", ex);
        }

        using (process)
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (stdin is not null)
            {
                try
                {
                    process.StandardInput.BaseStream.Write(stdin);
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // It exited early; the exit code and its message say why.
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(stdin);
                }
            }

            if (!process.WaitForExit(Timeout))
            {
                process.Kill();
                throw new SessionProtectionException($"{Program} did not finish within {Timeout.TotalSeconds:0} seconds.");
            }

            return (process.ExitCode, output.Result, error.Result);
        }
    }
}
