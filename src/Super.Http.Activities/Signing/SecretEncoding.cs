using System.Text;
using System.Text.Json;

namespace Super.Http.Activities;

/// <summary>How the text of a shared secret stands for its bytes.</summary>
public enum SecretEncoding
{
    /// <summary>The bytes of the text in UTF-8. The default.</summary>
    Utf8,
    /// <summary>Base64 with the standard alphabet.</summary>
    Base64,
    /// <summary>Base64 with the URL alphabet and without padding.</summary>
    Base64Url,
    /// <summary>Two hexadecimal digits for each byte.</summary>
    Hex
}

internal static class SecretText
{
    internal static byte[] Decode(string? text, SecretEncoding encoding)
    {
        byte[]? bytes = string.IsNullOrEmpty(text) ? null : encoding switch
        {
            SecretEncoding.Utf8 => Encoding.UTF8.GetBytes(text),
            SecretEncoding.Base64 => Base64(text),
            SecretEncoding.Base64Url => Base64Url(text),
            SecretEncoding.Hex => Hex(text),
            _ => null
        };
        return bytes is { Length: > 0 } ? bytes
            : throw new SignatureSettingsException("The shared secret is empty or does not match its encoding.");
    }

    // A shared secret is random text. A PEM or JWK document in its place is a key of another algorithm.
    // RFC 8725, section 2.1 describes the attack that starts with a public key as an HMAC secret.
    internal static void RefuseKeyDocument(string text)
    {
        if (text.Contains("-----BEGIN", StringComparison.Ordinal) || IsJsonWebKey(text))
            throw new SignatureSettingsException("The shared secret is a PEM or JSON key document. Pass the secret itself, or use an algorithm for RSA or EC keys.");
    }

    // Random text can start with the same character, so only a whole key or key set counts.
    private static bool IsJsonWebKey(string text)
    {
        if (!text.TrimStart().StartsWith('{')) return false;
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return document.RootElement.TryGetProperty("kty", out _) || document.RootElement.TryGetProperty("keys", out _);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { return false; }
    }

    /// <summary>Strict: no white space, no missing padding and no unused bits.</summary>
    internal static byte[]? Base64(string text)
    {
        var bytes = new byte[text.Length / 4 * 3];
        if (text.Length % 4 != 0 || !Convert.TryFromBase64String(text, bytes, out int length)) return null;
        Array.Resize(ref bytes, length);
        return Convert.ToBase64String(bytes) == text ? bytes : null;
    }

    /// <summary>Strict base64url of RFC 7515: no white space, no padding and no unused bits.</summary>
    internal static byte[]? Base64Url(string text) =>
        text.Length % 4 == 1 || text.Any(c => c is '+' or '/' or '=') ? null
            : Base64(text.Replace('-', '+').Replace('_', '/').PadRight((text.Length + 3) / 4 * 4, '='));

    internal static string ToBase64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static byte[]? Hex(string text) =>
        text.Length % 2 == 0 && text.All(Uri.IsHexDigit) ? Convert.FromHexString(text) : null;
}
