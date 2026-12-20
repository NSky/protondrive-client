using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace NSkyLabs.ProtonDrive.Core.Auth;

/// <summary>The session could not be encrypted or decrypted.</summary>
internal sealed class SessionProtectionException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

/// <summary>Encrypts the saved session at rest (see <see cref="SessionStore"/>).</summary>
internal interface ISessionProtector
{
    /// <summary>
    /// New logins are saved encrypted unless the user turned encryption off: true where it needs no setup (DPAPI on
    /// Windows, the keychain on macOS, systemd-creds where systemd 256 or newer is installed). Elsewhere encryption is
    /// turned on by the user.
    /// </summary>
    bool EncryptsByDefault => false;

    byte[] Protect(byte[] plaintext);

    byte[] Unprotect(byte[] ciphertext);
}

/// <summary>The session encryption of this OS.</summary>
internal static class SessionProtectors
{
    public static ISessionProtector ForThisOS() =>
        OperatingSystem.IsWindows() ? DpapiProtector.Instance
        : OperatingSystem.IsMacOS() ? KeychainProtector.Instance
        : SystemdCredentialProtector.Instance;
}

/// <summary>
/// Encrypts with Windows DPAPI for the current user: the key comes from the user's Windows login, so a copy of the
/// file is useless to another user or on another computer.
/// </summary>
/// <remarks>
/// Like <see cref="SystemdCredentialProtector"/>, it protects copies of the file, not the running account: other
/// programs running as the same user can decrypt it too. It is fast and needs no setup, so it is on by default.
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed class DpapiProtector : ISessionProtector
{
    /// <summary>Mixed into the encryption: data that another app encrypted with DPAPI is refused.</summary>
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("protondrive-session");

    public static DpapiProtector Instance { get; } = new();

    public bool EncryptsByDefault => true;

    public byte[] Protect(byte[] plaintext)
    {
        try
        {
            return ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException ex)
        {
            throw new SessionProtectionException($"Windows could not encrypt the session: {ex.Message}", ex);
        }
    }

    public byte[] Unprotect(byte[] ciphertext)
    {
        try
        {
            return ProtectedData.Unprotect(ciphertext, Entropy, DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException ex)
        {
            throw new SessionProtectionException(
                $"Windows could not decrypt the session; it was encrypted for another user or on another computer: {ex.Message}", ex);
        }
    }
}

/// <summary>
/// Encrypts with <c>systemd-creds --user</c> (systemd 256 or newer): the key is held by the system (and the TPM,
/// when there is one) and the credential is bound to this user, so a copy of the file is useless anywhere else.
/// </summary>
/// <remarks>
/// It works without a desktop session or keyring, so the background sync keeps running after logout and after a
/// reboot. Other programs running as the same user can still ask systemd to decrypt it: this protects copies of the
/// file (backups, a stolen disk, a pasted file), not the running account. Decrypting takes about 1.5 seconds,
/// which is why <see cref="SessionStore"/> decrypts at most once per change of the file. It is the default for new
/// logins when <c>systemd-creds --version</c> reports systemd 256 or newer; if encrypting still fails then, the
/// login fails too, rather than being saved as a plain file (see <see cref="SessionStore"/>).
/// </remarks>
internal sealed class SystemdCredentialProtector : ISessionProtector
{
    /// <summary>
    /// An absolute path, like <see cref="MacKeychain"/>'s: this is the boundary the default Linux encryption relies
    /// on, so it must not resolve through <c>PATH</c>, where a writable directory earlier in it could substitute a
    /// different binary that silently defeats encryption.
    /// </summary>
    private const string Program = "/usr/bin/systemd-creds";

    /// <summary>Embedded in the credential: one encrypted for another purpose is refused.</summary>
    private const string CredentialName = "protondrive-session";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>The first systemd release whose <c>systemd-creds</c> has <c>--user</c>.</summary>
    private const int MinimumSystemdVersion = 256;

    private readonly Lazy<bool> _available = new(IsAvailable);

    public static SystemdCredentialProtector Instance { get; } = new();

    /// <summary>Checked once per process, and only when neither session file exists (a new login).</summary>
    public bool EncryptsByDefault => _available.Value;

    public byte[] Protect(byte[] plaintext) => Run("encrypt", plaintext);

    public byte[] Unprotect(byte[] ciphertext) => Run("decrypt", ciphertext);

    private static bool IsAvailable()
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo(Program, "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromSeconds(10)))
            {
                process.Kill();
                return false;
            }

            return process.ExitCode == 0 && ParseVersion(output.Result) >= MinimumSystemdVersion;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    /// <summary>The release number in <c>systemd 262 (262.2-1-arch)</c>, the first line of <c>--version</c>.</summary>
    internal static int ParseVersion(string versionOutput)
    {
        var words = versionOutput.Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
        return words is ["systemd", var number, ..] && int.TryParse(number, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var version)
            ? version
            : 0;
    }

    private static byte[] Run(string verb, byte[] input)
    {
        var startInfo = new ProcessStartInfo(Program)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        foreach (var arg in new[] { "--user", verb, $"--name={CredentialName}", "-", "-" })
        {
            startInfo.ArgumentList.Add(arg);
        }

        Process process;
        try
        {
            process = Process.Start(startInfo) ?? throw new SessionProtectionException("Could not start systemd-creds.");
        }
        catch (Win32Exception ex)
        {
            throw new SessionProtectionException("systemd-creds was not found; encrypting the session needs systemd 256 or newer.", ex);
        }

        using (process)
        {
            var output = new MemoryStream();
            var copyOutput = process.StandardOutput.BaseStream.CopyToAsync(output);
            var error = process.StandardError.ReadToEndAsync();

            try
            {
                process.StandardInput.BaseStream.Write(input);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // It exited early; the exit code and its message say why.
            }

            if (!process.WaitForExit(Timeout))
            {
                process.Kill();
                throw new SessionProtectionException($"systemd-creds {verb} did not finish within {Timeout.TotalSeconds:0} seconds.");
            }

            copyOutput.Wait();
            if (process.ExitCode != 0)
            {
                var message = error.Result.Trim();
                throw new SessionProtectionException(
                    $"systemd-creds could not {verb} the session{(message.Length > 0 ? $": {message}" : $" (exit code {process.ExitCode})")}.");
            }

            return output.ToArray();
        }
    }
}
