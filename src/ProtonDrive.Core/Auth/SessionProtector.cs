using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace NSkyLabs.ProtonDrive.Core.Auth;

/// <summary>The session could not be encrypted or decrypted.</summary>
internal sealed class SessionProtectionException(string message, Exception? inner = null) : InvalidOperationException(message, inner)
{
    /// <summary>
    /// Set when the program that encrypts the session was found only outside the folders it is trusted in, and the
    /// user has not accepted it (see <see cref="ISessionProtector.UntrustedProgram"/>): it was not run.
    /// </summary>
    public string? UntrustedProgram { get; init; }
}

/// <summary>Encrypts the saved session at rest (see <see cref="SessionStore"/>).</summary>
internal interface ISessionProtector
{
    /// <summary>
    /// New logins are saved encrypted unless the user turned encryption off: true where it needs no setup (DPAPI on
    /// Windows, the keychain on macOS, systemd-creds where systemd 256 or newer is installed). Elsewhere encryption is
    /// turned on by the user.
    /// </summary>
    bool EncryptsByDefault => false;

    /// <summary>
    /// The program this protector would run, when it was found only outside the folders it is trusted in and the user
    /// has not accepted it yet; otherwise null. It is not run until <see cref="AcceptProgram"/>: until then
    /// <see cref="Protect"/> and <see cref="Unprotect"/> throw a <see cref="SessionProtectionException"/> naming it.
    /// </summary>
    string? UntrustedProgram => null;

    /// <summary>Trusts <paramref name="path"/> from now on, also in later processes (the user accepted it).</summary>
    void AcceptProgram(string path) => throw new NotSupportedException("This session encryption runs no program that needs accepting.");

    byte[] Protect(byte[] plaintext);

    byte[] Unprotect(byte[] ciphertext);
}

/// <summary>The session encryption of this OS.</summary>
internal static class SessionProtectors
{
    /// <param name="configDirectory">Where the session is kept; on Linux, also where an accepted systemd-creds is remembered.</param>
    public static ISessionProtector ForThisOS(string configDirectory) =>
        OperatingSystem.IsWindows() ? DpapiProtector.Instance
        : OperatingSystem.IsMacOS() ? KeychainProtector.Instance
        : new SystemdCredentialProtector(configDirectory);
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
/// logins when <c>systemd-creds --version</c> reports systemd 256 or newer; if encrypting a new login fails then, the
/// user is asked whether to save it as a plain file (see <see cref="SessionStore.SaveNewLogin"/>).
/// <para>
/// It runs <c>systemd-creds</c> from one of the <see cref="TrustedFolders"/>, never by bare name: a program of that
/// name earlier in <c>PATH</c> would otherwise see the session in clear. Found only elsewhere in <c>PATH</c> (a
/// home-made build, a Nix profile), it is <see cref="UntrustedProgram"/> and is not run, not even for
/// <c>--version</c>, until the user accepts it; the accepted path is remembered in <c>systemd-creds.path</c> next to
/// the session, so the background sync, whose <c>PATH</c> differs, uses the same program.
/// </para>
/// </remarks>
internal sealed class SystemdCredentialProtector(string configDirectory, IReadOnlyList<string>? trustedFolders = null, string? pathVariable = null)
    : ISessionProtector
{
    /// <summary>
    /// Folders only root can write to, where distributions install systemd-creds: <c>/usr/bin</c> (and <c>/bin</c>,
    /// on systems that still keep it apart), and NixOS's system profile.
    /// </summary>
    public static readonly IReadOnlyList<string> TrustedFolders = ["/usr/bin", "/bin", "/run/current-system/sw/bin"];

    private const string ProgramName = "systemd-creds";

    /// <summary>Embedded in the credential: one encrypted for another purpose is refused.</summary>
    private const string CredentialName = "protondrive-session";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>The first systemd release whose <c>systemd-creds</c> has <c>--user</c>.</summary>
    private const int MinimumSystemdVersion = 256;

    private readonly IReadOnlyList<string> _trustedFolders = trustedFolders ?? TrustedFolders;
    private readonly object _gate = new();
    private ProgramLocation? _location;
    private bool? _available;

    /// <summary>Where the path of a systemd-creds the user accepted is kept.</summary>
    public string AcceptedProgramFile { get; } = Path.Combine(configDirectory, "systemd-creds.path");

    /// <summary>
    /// Checked once per process, and only when neither session file exists (a new login). A systemd-creds found only
    /// outside the trusted folders counts as the default, so that a new login asks whether to accept it; its version
    /// is checked once it is accepted.
    /// </summary>
    public bool EncryptsByDefault
    {
        get
        {
            var location = Locate();
            if (location is null || !OperatingSystem.IsLinux())
            {
                return false;
            }

            if (!location.Value.Trusted)
            {
                return true;
            }

            lock (_gate)
            {
                return _available ??= IsAvailable(location.Value.Path);
            }
        }
    }

    public string? UntrustedProgram => Locate() is { Trusted: false } location ? location.Path : null;

    public void AcceptProgram(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
        {
            throw new SessionProtectionException($"{path} is not a program that can be accepted.");
        }

        PrivateDirectory.Ensure(configDirectory);
        PrivateFile.WriteAtomically(AcceptedProgramFile, Encoding.UTF8.GetBytes(path + "\n"));
        lock (_gate)
        {
            _location = new ProgramLocation(path, Trusted: true);
            _available = null;
        }
    }

    public byte[] Protect(byte[] plaintext) => Run("encrypt", plaintext);

    public byte[] Unprotect(byte[] ciphertext) => Run("decrypt", ciphertext);

    /// <summary>Where systemd-creds is, and whether it may be run; null when it is nowhere. Looked up once.</summary>
    internal ProgramLocation? Locate()
    {
        lock (_gate)
        {
            return _location ??= Find(_trustedFolders, ReadAcceptedProgram(), pathVariable ?? Environment.GetEnvironmentVariable("PATH"));
        }
    }

    /// <summary>
    /// The first systemd-creds in <paramref name="trustedFolders"/>; else <paramref name="accepted"/>, if it still
    /// exists; else the first in <paramref name="pathVariable"/>, untrusted.
    /// </summary>
    internal static ProgramLocation? Find(IReadOnlyList<string> trustedFolders, string? accepted, string? pathVariable)
    {
        foreach (var folder in trustedFolders)
        {
            var candidate = Path.Join(folder, ProgramName);
            if (File.Exists(candidate))
            {
                return new ProgramLocation(candidate, Trusted: true);
            }
        }

        if (accepted is not null && File.Exists(accepted))
        {
            return new ProgramLocation(accepted, Trusted: true);
        }

        foreach (var folder in (pathVariable ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            // A relative entry ("." or "bin") depends on the current folder: never a place to run this from.
            if (!Path.IsPathFullyQualified(folder))
            {
                continue;
            }

            var candidate = Path.Join(folder, ProgramName);
            if (File.Exists(candidate))
            {
                return new ProgramLocation(candidate, Trusted: false);
            }
        }

        return null;
    }

    private string? ReadAcceptedProgram()
    {
        try
        {
            var path = File.ReadAllText(AcceptedProgramFile).Trim();
            return Path.IsPathFullyQualified(path) ? path : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsAvailable(string program)
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo(program, "--version")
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

    private byte[] Run(string verb, byte[] input)
    {
        var location = Locate() ?? throw new SessionProtectionException("systemd-creds was not found; encrypting the session needs systemd 256 or newer.");
        if (!location.Trusted)
        {
            throw new SessionProtectionException(
                $"systemd-creds was found only at {location.Path}, outside the folders it is trusted in ({string.Join(", ", _trustedFolders)}), and has not been accepted.")
            {
                UntrustedProgram = location.Path,
            };
        }

        var startInfo = new ProcessStartInfo(location.Path)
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
            throw new SessionProtectionException($"{location.Path} could not be started: {ex.Message}", ex);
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

/// <summary>Where a program is, and whether it may be run without asking.</summary>
internal readonly record struct ProgramLocation(string Path, bool Trusted);
