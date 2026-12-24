using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Super.DataProtection.Activities;

// Deterministic authenticated encryption in the SIV form of Rogaway and Shrimpton, built only from
// the HKDF, HMAC-SHA-256 and AES-256-CBC of .NET. docs/token-format.md explains every step and has
// test vectors. Stored tokens depend on it, so a change needs a new prefix.
internal static class ValueToken
{
    internal const string Prefix = "sdt1.";
    internal const string DefaultKeyId = "k1";
    private const int Block = 16;
    private static readonly byte[] Salt = Encoding.ASCII.GetBytes("Super.DataProtection");
    private static readonly byte[] Label = Encoding.ASCII.GetBytes("sdt1");
    // Reject half of a surrogate pair. The default encoding would store another character instead.
    private static readonly UTF8Encoding Utf8 = new(false, throwOnInvalidBytes: true);

    internal static string Create(byte[] key, string? keyId, string? context, string value)
    {
        keyId = string.IsNullOrEmpty(keyId) ? DefaultKeyId : keyId;
        if (!IsKeyId(keyId))
            throw new ArgumentException("Key ID takes 1 to 32 letters, digits, underscores or hyphens.", "KeyId");
        var padded = Pad(value);
        byte[]? keys = null;
        try
        {
            keys = Derive(key);
            var iv = SyntheticIv(keys, keyId, context, padded);
            using var aes = Cipher(keys);
            return Prefix + keyId + "." + Encode([.. iv, .. aes.EncryptCbc(padded, iv, PaddingMode.None)]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(padded);
            CryptographicOperations.ZeroMemory(keys);
        }
    }

    internal static string Read(byte[] key, string? context, string token)
    {
        if (!token.StartsWith(Prefix, StringComparison.Ordinal))
            throw new FormatException($"The text is not a token from Tokenize Value. A token starts with {Prefix}");
        var parts = token.Split('.');
        if (parts.Length != 3 || !IsKeyId(parts[1]) || Decode(parts[2]) is not { } body
            || body.Length < 2 * Block || body.Length % Block != 0) throw Rejected();

        byte[]? keys = null, padded = null;
        try
        {
            keys = Derive(key);
            using var aes = Cipher(keys);
            padded = aes.DecryptCbc(body.AsSpan(Block), body.AsSpan(0, Block), PaddingMode.None);
            // The tag covers the padding. Nothing looks at the decrypted bytes before this check.
            if (!CryptographicOperations.FixedTimeEquals(SyntheticIv(keys, parts[1], context, padded), body.AsSpan(0, Block)))
                throw Rejected();
            return Utf8.GetString(padded, 0, padded.Length - padded[^1]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(padded);
            CryptographicOperations.ZeroMemory(keys);
        }
    }

    // The caller cannot act on the difference, and an attacker could.
    private static CryptographicException Rejected() =>
        new("The token could not be restored. The key or the context differs from the one that created it, or the token was changed.");

    // The first half authenticates and the second half encrypts.
    private static byte[] Derive(byte[] key) => HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 64, Salt, Label);

    private static Aes Cipher(byte[] keys)
    {
        var aes = Aes.Create();
        var half = keys[32..];
        aes.Key = half;
        CryptographicOperations.ZeroMemory(half);
        return aes;
    }

    // Each part has its length in front, so no two inputs share one encoding.
    private static byte[] SyntheticIv(byte[] keys, string keyId, string? context, byte[] padded)
    {
        byte[][] parts = [Label, Encoding.ASCII.GetBytes(keyId), Bytes(context ?? "", "Context"), padded];
        var input = new byte[parts.Sum(static part => 4 + part.Length)];
        int at = 0;
        foreach (var part in parts)
        {
            BinaryPrimitives.WriteInt32BigEndian(input.AsSpan(at), part.Length);
            part.CopyTo(input, at + 4);
            at += 4 + part.Length;
        }
        try { return HMACSHA256.HashData(keys.AsSpan(0, 32), input)[..Block]; }
        finally { CryptographicOperations.ZeroMemory(input); }
    }

    // One to sixteen bytes that each hold their number, as in PKCS #7.
    private static byte[] Pad(string value)
    {
        var bytes = Bytes(value, "Value");
        var padded = new byte[(bytes.Length / Block + 1) * Block];
        padded.AsSpan(bytes.Length).Fill((byte)(padded.Length - bytes.Length));
        bytes.CopyTo(padded, 0);
        CryptographicOperations.ZeroMemory(bytes);
        return padded;
    }

    private static byte[] Bytes(string text, string input)
    {
        try { return Utf8.GetBytes(text); }
        // The original message names the character and its position.
        catch (EncoderFallbackException) { throw new ArgumentException($"{input} contains an incomplete Unicode character.", input); }
    }

    private static bool IsKeyId(string id) =>
        id.Length is >= 1 and <= 32 && id.All(static c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-');

    private static string Encode(byte[] body) => Convert.ToBase64String(body).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[]? Decode(string text)
    {
        var body = new byte[text.Length];
        var base64 = text.Replace('-', '+').Replace('_', '/').PadRight((text.Length + 3) / 4 * 4, '=');
        // Base64 can write the same bytes in several ways. Accept only the one that Encode writes.
        return Convert.TryFromBase64String(base64, body, out int size) && Encode(body[..size]) == text ? body[..size] : null;
    }
}
