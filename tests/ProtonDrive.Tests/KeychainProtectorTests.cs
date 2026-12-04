using System.Text;
using NSkyLabs.ProtonDrive.Core.Auth;

namespace NSkyLabs.ProtonDrive.Tests;

/// <summary>The macOS session encryption: AES-256-GCM under a key kept in the keychain (here, in memory).</summary>
public sealed class KeychainProtectorTests
{
    private static readonly byte[] Session = Encoding.UTF8.GetBytes("""{"accessToken":"secret"}""");

    [Fact]
    public void A_session_comes_back_as_it_was_and_each_encryption_differs()
    {
        var protector = new KeychainProtector(new MemoryKeys());

        var first = protector.Protect(Session);
        var second = protector.Protect(Session);

        Assert.Equal(Session, protector.Unprotect(first));
        Assert.NotEqual(first, second);
        Assert.False(first.AsSpan().IndexOf("secret"u8) >= 0, "the session must not be readable in the file");
        Assert.True(protector.EncryptsByDefault);
    }

    [Fact]
    public void The_key_is_created_once_and_reused()
    {
        var keys = new MemoryKeys();
        var protector = new KeychainProtector(keys);

        protector.Protect(Session);
        protector.Protect(Session);

        Assert.Equal(1, keys.Adds);
    }

    [Fact]
    public void When_another_process_stored_a_key_first_that_key_is_used()
    {
        var keys = new MemoryKeys { RaceWinner = Enumerable.Repeat((byte)7, 32).ToArray() };
        var protector = new KeychainProtector(keys);

        var ciphertext = protector.Protect(Session);

        Assert.Equal(Session, new KeychainProtector(new MemoryKeys { Key = keys.RaceWinner }).Unprotect(ciphertext));
    }

    [Fact]
    public void A_changed_file_or_another_key_is_refused()
    {
        var protector = new KeychainProtector(new MemoryKeys());
        var ciphertext = protector.Protect(Session);

        var tampered = (byte[])ciphertext.Clone();
        tampered[^1] ^= 1;
        Assert.Throws<SessionProtectionException>(() => protector.Unprotect(tampered));
        Assert.Throws<SessionProtectionException>(() => new KeychainProtector(new MemoryKeys { Key = new byte[32] }).Unprotect(ciphertext));
        Assert.Throws<SessionProtectionException>(() => protector.Unprotect(Encoding.ASCII.GetBytes("not ours at all")));
    }

    [Fact]
    public void Without_its_key_the_session_cannot_be_decrypted()
    {
        var keys = new MemoryKeys();
        var ciphertext = new KeychainProtector(keys).Protect(Session);
        keys.Key = null;

        var error = Assert.Throws<SessionProtectionException>(() => new KeychainProtector(keys).Unprotect(ciphertext));
        Assert.Contains("keychain", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_command_that_stores_the_key_needs_no_quoting()
    {
        var command = MacKeychain.AddCommand(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray());

        Assert.StartsWith("add-generic-password -s io.github.nsky.protondrive -a session-key ", command, StringComparison.Ordinal);
        Assert.EndsWith(" -w 000102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F\n", command, StringComparison.Ordinal);
        Assert.DoesNotContain('"', command);
        Assert.DoesNotContain('\'', command);
    }

    /// <summary>A keychain in memory. With <see cref="RaceWinner"/>, another process stores its key first.</summary>
    private sealed class MemoryKeys : ISessionKeyStore
    {
        public byte[]? Key { get; set; }

        public byte[]? RaceWinner { get; init; }

        public int Adds { get; private set; }

        public byte[]? Find() => Key is null ? null : (byte[])Key.Clone();

        public void Add(byte[] key)
        {
            Adds++;
            Key = RaceWinner ?? (byte[])key.Clone();
        }
    }
}
