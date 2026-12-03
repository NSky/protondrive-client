using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NSkyLabs.ProtonDrive.Core.Auth;

/// <summary>
/// The parts of signing in through the browser ("session forking", as Proton's own CLI does it) that need no network:
/// the sign-in address and the payload the signed-in browser sends back.
/// </summary>
/// <remarks>
/// The app asks Proton for a fork (a selector and a user code), opens
/// <c>https://account.proton.me/desktop/login</c> with the user code and a random key in the address's fragment (which
/// browsers never send to a server), and polls the selector. Once the user has signed in, Proton returns a new
/// session's tokens and the key password, encrypted in the browser with that key (AES-256-GCM).
/// </remarks>
internal static class BrowserLogin
{
    public const string AccountHost = "https://account.proton.me";

    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(10);

    private const int NonceLength = 12;
    private const int TagLength = 16;
    private static readonly byte[] AssociatedData = "fork"u8.ToArray();

    /// <summary>The client ID Proton expects in the sign-in address: <c>cli-drive</c> for Proton's own CLI, <c>external-drive</c> otherwise.</summary>
    public static string ClientIdFor(string appVersion) =>
        appVersion.StartsWith("cli-drive", StringComparison.Ordinal) ? "cli-drive" : "external-drive";

    /// <summary>The address the user signs in at; <paramref name="key"/> stays in the fragment, so only the browser sees it.</summary>
    public static Uri SignInUrl(string clientId, string userCode, ReadOnlySpan<byte> key, string accountHost = AccountHost)
    {
        var payload = $"0:{userCode}:{Convert.ToBase64String(key)}:{clientId}";
        return new Uri($"{accountHost}/desktop/login?app=drive&pv=3#payload={Uri.EscapeDataString(payload)}");
    }

    /// <summary>
    /// Decrypts the fork payload and returns the key password it carries: the secret that unlocks the user's keys,
    /// in the same form <c>ProtonApiSession.ApplyDataPasswordAsync</c> derives from a password.
    /// </summary>
    public static byte[] DecryptKeyPassword(ReadOnlySpan<byte> key, string encryptedPayload)
    {
        byte[] blob;
        try
        {
            blob = Convert.FromBase64String(encryptedPayload);
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException("The sign-in payload from Proton is not valid base64.", ex);
        }

        if (blob.Length < NonceLength + TagLength)
        {
            throw new InvalidOperationException("The sign-in payload from Proton is too short.");
        }

        var nonce = blob.AsSpan(0, NonceLength);
        var tag = blob.AsSpan(blob.Length - TagLength);
        var ciphertext = blob.AsSpan(NonceLength, blob.Length - NonceLength - TagLength);
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new AesGcm(key, TagLength);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, AssociatedData);

            using var json = JsonDocument.Parse(plaintext);
            if (json.RootElement.ValueKind != JsonValueKind.Object
                || !json.RootElement.TryGetProperty("keyPassword", out var keyPassword)
                || keyPassword.ValueKind != JsonValueKind.String)
            {
                throw new InvalidOperationException("The sign-in payload from Proton has no key password.");
            }

            return Encoding.UTF8.GetBytes(keyPassword.GetString()!);
        }
        catch (AuthenticationTagMismatchException ex)
        {
            throw new InvalidOperationException("The sign-in payload from Proton could not be decrypted.", ex);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("The sign-in payload from Proton is not valid.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }
}
