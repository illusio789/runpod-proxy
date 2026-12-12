using System.Security.Cryptography;

namespace RunPodProxy;

/// <summary>
/// Minimal Fernet (https://github.com/fernet/spec) implementation, compatible with Python's
/// cryptography.fernet. The first key encrypts; every key is tried when decrypting (rotation).
/// </summary>
public sealed class Fernet
{
    private readonly (byte[] Sign, byte[] Enc)[] _keys;

    public Fernet(string commaSeparatedKeys)
    {
        _keys = commaSeparatedKeys
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(k =>
            {
                var raw = Base64UrlDecode(k);
                if (raw.Length != 32) throw new FormatException("Each Fernet key must be 32 bytes, url-safe base64 encoded.");
                return (raw[..16], raw[16..]);
            })
            .ToArray();
        if (_keys.Length == 0) throw new FormatException("No Fernet key supplied.");
    }

    public string Encrypt(string plaintext)
    {
        var (sign, enc) = _keys[0];
        using var aes = Aes.Create();
        aes.Key = enc;
        aes.GenerateIV(); // fresh random 128-bit IV per message
        var cipher = aes.EncryptCbc(System.Text.Encoding.UTF8.GetBytes(plaintext), aes.IV, PaddingMode.PKCS7);

        var body = new byte[1 + 8 + 16 + cipher.Length];
        body[0] = 0x80;
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        for (var i = 0; i < 8; i++) body[1 + i] = (byte)(ts >> (56 - 8 * i));
        aes.IV.CopyTo(body, 9);
        cipher.CopyTo(body, 25);

        var token = new byte[body.Length + 32];
        body.CopyTo(token, 0);
        HMACSHA256.HashData(sign, body).CopyTo(token, body.Length);
        return Convert.ToBase64String(token).Replace('+', '-').Replace('/', '_');
    }

    public string Decrypt(string token)
    {
        var data = Base64UrlDecode(token);
        if (data.Length < 1 + 8 + 16 + 16 + 32 || data[0] != 0x80) throw new CryptographicException("Invalid token.");
        var body = data.AsSpan(0, data.Length - 32);
        var mac = data.AsSpan(data.Length - 32);

        foreach (var (sign, enc) in _keys)
        {
            if (!CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(sign, body), mac)) continue;
            using var aes = Aes.Create();
            aes.Key = enc;
            var plain = aes.DecryptCbc(body[25..], body[9..25], PaddingMode.PKCS7);
            return System.Text.Encoding.UTF8.GetString(plain);
        }
        throw new CryptographicException("Invalid token.");
    }

    private static byte[] Base64UrlDecode(string s)
    {
        s = s.Trim().Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}
