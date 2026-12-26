using System.Formats.Asn1;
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
        if (bytes is not { Length: > 0 }) throw new SignatureSettingsException("The shared secret is empty or does not match its encoding.");

        // RFC 8725, section 2.1: with a public key as an HMAC secret, everyone who knows the key can sign.
        // A key is often stored as Base64 without its PEM lines. That text is as public as the key, so look behind it too.
        string inner = string.Concat(Encoding.UTF8.GetString(bytes).Where(c => !char.IsWhiteSpace(c)));
        byte[]?[] forms = [bytes, Base64Url(inner.TrimEnd('=').Replace('+', '-').Replace('/', '_')), Hex(inner)];
        return !forms.Any(IsKeyDocument) ? bytes : throw new SignatureSettingsException(
            "The shared secret is a public key, a certificate or another key document. Pass the secret itself. HMAC does not work with RSA or EC keys.");
    }

    private static bool IsKeyDocument(byte[]? bytes)
    {
        if (bytes == null) return false;
        string text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        return text.Contains("-----BEGIN", StringComparison.Ordinal) || IsJsonWebKey(text) || IsDerKey(bytes);
    }

    // In DER a public key is a sequence of its algorithm (0x30) and a bit string (0x03), or in PKCS #1 of two integers (0x02).
    // A certificate has one more sequence. Random bytes do not have such parts.
    private static bool IsDerKey(byte[] bytes)
    {
        try
        {
            var whole = new AsnReader(bytes, AsnEncodingRules.DER);
            var parts = whole.ReadSequence();
            var kinds = new List<byte>();
            while (parts.HasData) kinds.Add(parts.ReadEncodedValue().Span[0]);
            return !whole.HasData && kinds is [0x30, 0x03] or [0x02, 0x02] or [0x30, 0x30, 0x03];
        }
        catch (AsnContentException) { return false; }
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
