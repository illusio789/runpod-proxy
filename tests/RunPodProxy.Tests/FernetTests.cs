using System.Security.Cryptography;
using RunPodProxy;

namespace RunPodProxy.Tests;

public class FernetTests
{
    private const string Key = "cw_0x689RpI-jtRR7oE8h_eQsKImvJapLeSbXpwF4e4=";

    // Produced by Python's cryptography.fernet.Fernet(Key).encrypt_at_time(b"hello", 0).
    private const string PythonToken =
        "gAAAAAAAAAAA7JsmOJtz3jzFrboTkJMChRNjCOF0ySq6eOjW9bmu1iSPPXCtYfE8yre1QHoYP-hbeQs6ONn3ZBclYu_aA-yKVA==";

    private static string NewKey() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_');

    [Fact]
    public void Decrypts_token_made_by_python_fernet() =>
        Assert.Equal("hello", new Fernet(Key).Decrypt(PythonToken));

    [Theory]
    [InlineData("")]
    [InlineData("plain ascii")]
    [InlineData("héllo 👋 日本語")]
    public void Round_trips(string text)
    {
        var f = new Fernet(Key);
        Assert.Equal(text, f.Decrypt(f.Encrypt(text)));
    }

    [Fact]
    public void Same_plaintext_gives_different_ciphertext()
    {
        var f = new Fernet(Key);
        Assert.NotEqual(f.Encrypt("same"), f.Encrypt("same"));
    }

    [Fact]
    public void Tampered_token_is_rejected()
    {
        var f = new Fernet(Key);
        var token = f.Encrypt("secret");
        var chars = token.ToCharArray();
        chars[40] = chars[40] == 'A' ? 'B' : 'A';
        Assert.Throws<CryptographicException>(() => f.Decrypt(new string(chars)));
    }

    [Fact]
    public void Wrong_key_is_rejected() =>
        Assert.Throws<CryptographicException>(() => new Fernet(NewKey()).Decrypt(new Fernet(Key).Encrypt("x")));

    [Fact]
    public void Rotation_first_key_encrypts_all_keys_decrypt()
    {
        var old = NewKey();
        var oldToken = new Fernet(old).Encrypt("old");
        var rotated = new Fernet($"{Key},{old}");
        Assert.Equal("old", rotated.Decrypt(oldToken));
        // New tokens use the first key only.
        Assert.Equal("new", new Fernet(Key).Decrypt(rotated.Encrypt("new")));
        Assert.Throws<CryptographicException>(() => new Fernet(old).Decrypt(rotated.Encrypt("new")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-key")]
    [InlineData("AAAA")] // valid base64 but wrong length
    public void Invalid_keys_are_rejected(string key) =>
        Assert.ThrowsAny<FormatException>(() => new Fernet(key));

    [Fact]
    public void Garbage_token_is_rejected() =>
        Assert.Throws<CryptographicException>(() => new Fernet(Key).Decrypt("AAAA"));
}
