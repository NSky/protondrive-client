using System.Security.Cryptography;
using System.Text;
using NSkyLabs.ProtonDrive.Core.Auth;

namespace NSkyLabs.ProtonDrive.Tests;

/// <summary>Signing in through the browser: the sign-in address and the payload the browser sends back.</summary>
public sealed class BrowserLoginTests
{
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

    [Theory]
    [InlineData("external-drive-protondrive@0.4.1-stable", "external-drive")]
    [InlineData("cli-drive@1.0.0", "cli-drive")]
    public void The_client_id_follows_the_app_version(string appVersion, string expected)
    {
        Assert.Equal(expected, BrowserLogin.ClientIdFor(appVersion));
    }

    [Fact]
    public void The_key_is_only_in_the_fragment_of_the_sign_in_address()
    {
        var url = BrowserLogin.SignInUrl("external-drive", "ABCD1234", Key);

        Assert.Equal("https", url.Scheme);
        Assert.Equal("account.proton.me", url.Host);
        Assert.Equal("/desktop/login", url.AbsolutePath);
        Assert.Equal("?app=drive&pv=3", url.Query);
        Assert.DoesNotContain(Convert.ToBase64String(Key), url.GetLeftPart(UriPartial.Query));

        var payload = Uri.UnescapeDataString(url.Fragment["#payload=".Length..]);
        Assert.Equal($"0:ABCD1234:{Convert.ToBase64String(Key)}:external-drive", payload);
    }

    [Fact]
    public void The_payload_gives_back_the_key_password()
    {
        var payload = Encrypt(Key, """{"type":"default","keyPassword":"abc.DEF/123"}""");

        Assert.Equal("abc.DEF/123"u8.ToArray(), BrowserLogin.DecryptKeyPassword(Key, payload));
    }

    [Fact]
    public void A_payload_for_another_key_is_refused()
    {
        var otherKey = RandomNumberGenerator.GetBytes(32);
        var payload = Encrypt(otherKey, """{"keyPassword":"secret"}""");

        Assert.Throws<InvalidOperationException>(() => BrowserLogin.DecryptKeyPassword(Key, payload));
    }

    [Theory]
    [InlineData("""{"type":"default"}""")]
    [InlineData("""{"keyPassword":42}""")]
    [InlineData("""not json""")]
    public void A_payload_without_a_key_password_is_refused(string json)
    {
        Assert.Throws<InvalidOperationException>(() => BrowserLogin.DecryptKeyPassword(Key, Encrypt(Key, json)));
    }

    [Theory]
    [InlineData("not base64!")]
    [InlineData("AAAA")]
    public void A_malformed_payload_is_refused(string payload)
    {
        Assert.Throws<InvalidOperationException>(() => BrowserLogin.DecryptKeyPassword(Key, payload));
    }

    /// <summary>What the browser does: AES-256-GCM, nonce + ciphertext + tag, with "fork" as associated data.</summary>
    private static string Encrypt(byte[] key, string json)
    {
        var plaintext = Encoding.UTF8.GetBytes(json);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, "fork"u8);
        return Convert.ToBase64String([.. nonce, .. ciphertext, .. tag]);
    }
}
