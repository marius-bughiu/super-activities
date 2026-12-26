using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Super.Shared;

/// <summary>Why a document is no usable policy.</summary>
/// <param name="reason">A fixed word for logs and events.</param>
/// <param name="detail">For the author of the policy. It can name a setting, but never repeats a value.</param>
internal sealed class PolicyException(string reason, string detail) : Exception(detail)
{
    internal string Reason => reason;
}

/// <summary>
/// A JSON Web Signature (RFC 7515) in compact form whose protected header carries the public key. The key alone
/// proves nothing. A reader trusts it only if the operator pinned the SHA-256 of its SubjectPublicKeyInfo.
/// </summary>
internal sealed record SignedDocument(byte[] Payload, string Algorithm, string Pin)
{
    internal const int MaxLength = 256 * 1024;
    // Keeps a signature that the same key made for another purpose from passing as a policy.
    internal const string Type = "super-policy+jws";
    internal const string Ecdsa = "ES256", RsaPss = "PS256";

    /// <summary>Check the document against the pinned keys. Throws <see cref="PolicyException"/>.</summary>
    internal static SignedDocument Verify(string document, IEnumerable<string> pins)
    {
        var result = Open(document);
        return pins.Contains(result.Pin, StringComparer.Ordinal) ? result
            : throw new PolicyException("unknown_key", $"The signing key {result.Pin} is not pinned.");
    }

    /// <summary>
    /// Check the signature with the key in the document. The result says which key signed it, not whether to trust it.
    /// </summary>
    internal static SignedDocument Open(string document)
    {
        document = document.Trim();
        if (document.Length > MaxLength) throw new PolicyException("too_large", "The document is larger than 256 KiB.");
        var parts = document.Split('.');
        if (parts.Length != 3) throw Malformed();
        byte[] payload = Decode(parts[1]), signature = Decode(parts[2]);
        var input = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
        try
        {
            using var header = JsonDocument.Parse(Decode(parts[0]), new JsonDocumentOptions { MaxDepth = 3 });
            var fields = Members(header.RootElement);
            // This reader supports no extension, so a critical one makes the document invalid.
            if (fields.ContainsKey("crit")) throw new PolicyException("unsupported", "The header has a critical extension.");
            if (Text(fields, "typ") != Type) throw new PolicyException("unsupported", $"The header needs the type {Type}.");
            var algorithm = Text(fields, "alg");
            var key = fields.TryGetValue("jwk", out var jwk) ? Members(jwk) : throw Malformed();
            // A public document must never contain the private half.
            if (key.ContainsKey("d")) throw Malformed();
            switch (algorithm)
            {
                case Ecdsa when Text(key, "kty") == "EC" && Text(key, "crv") == "P-256":
                {
                    byte[] x = Decode(Text(key, "x")), y = Decode(Text(key, "y"));
                    if (x.Length != 32 || y.Length != 32) throw Malformed();
                    using var ec = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = x, Y = y } });
                    // The signature is R and S with 32 bytes each, which is the default format in .NET too.
                    return signature.Length == 64 && ec.VerifyData(input, signature, HashAlgorithmName.SHA256)
                        ? new(payload, algorithm, PinOf(ec)) : throw BadSignature();
                }
                case RsaPss when Text(key, "kty") == "RSA":
                {
                    using var rsa = RSA.Create(new RSAParameters { Modulus = Decode(Text(key, "n")), Exponent = Decode(Text(key, "e")) });
                    if (rsa.KeySize is < 2048 or > 8192) throw new PolicyException("unsupported", "Use an RSA key with 2048 to 8192 bits.");
                    return rsa.VerifyData(input, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)
                        ? new(payload, algorithm, PinOf(rsa)) : throw BadSignature();
                }
                default: throw new PolicyException("unsupported", "Use ES256 with a P-256 key or PS256 with an RSA key.");
            }
        }
        // A text with an unpaired surrogate throws InvalidOperationException.
        catch (Exception ex) when (ex is JsonException or CryptographicException or InvalidOperationException) { throw Malformed(); }
    }

    /// <summary>SHA-256 of the public key in its X.509 form. A certificate with this key has the same one.</summary>
    internal static string PinOf(AsymmetricAlgorithm key) => Hash(key.ExportSubjectPublicKeyInfo());

    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    internal static bool ValidPin(string text) => text.Length == 64 && text.All(static c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Decode(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length % 4 == 1) throw Malformed();
        try
        {
            var bytes = Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight((text.Length + 3) / 4 * 4, '='));
            // One form per value. This also rejects padding, spaces and characters of the ordinary alphabet.
            return Encode(bytes) == text ? bytes : throw Malformed();
        }
        catch (FormatException) { throw Malformed(); }
    }

    private static Dictionary<string, JsonElement> Members(JsonElement element)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (element.ValueKind != JsonValueKind.Object) throw Malformed();
        foreach (var item in element.EnumerateObject())
            if (!result.TryAdd(item.Name, item.Value)) throw Malformed();
        return result;
    }

    private static string? Text(Dictionary<string, JsonElement> members, string name) =>
        members.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static PolicyException Malformed() => new("malformed", "This is not a signed policy in the compact JWS form.");
    private static PolicyException BadSignature() => new("bad_signature", "The signature does not match the document.");
}
