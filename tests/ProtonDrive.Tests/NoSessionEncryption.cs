using NSkyLabs.ProtonDrive.Core.Auth;

namespace NSkyLabs.ProtonDrive.Tests;

/// <summary>Keeps tests' sessions plain on every machine, without calling systemd-creds or DPAPI.</summary>
internal sealed class NoSessionEncryption : ISessionProtector
{
    public static NoSessionEncryption Instance { get; } = new();

    public bool EncryptsByDefault => false;

    public byte[] Protect(byte[] plaintext) => throw new InvalidOperationException("Tests using this keep sessions plain.");

    public byte[] Unprotect(byte[] ciphertext) => throw new InvalidOperationException("Tests using this keep sessions plain.");
}
