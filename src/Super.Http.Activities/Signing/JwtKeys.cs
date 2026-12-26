using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Super.Extensions;

namespace Super.Http.Activities;

/// <summary>The fixed parts of an algorithm. All of them come from the value that the author chose.</summary>
internal static class JwtAlgorithms
{
    internal static bool IsSecret(this JwtAlgorithm algorithm) => algorithm >= JwtAlgorithm.HS256;
    internal static bool IsCurve(this JwtAlgorithm algorithm) => algorithm is JwtAlgorithm.ES256 or JwtAlgorithm.ES384 or JwtAlgorithm.ES512;

    internal static HashAlgorithmName Hash(this JwtAlgorithm algorithm) => algorithm switch
    {
        JwtAlgorithm.PS256 or JwtAlgorithm.RS256 or JwtAlgorithm.ES256 or JwtAlgorithm.HS256 => HashAlgorithmName.SHA256,
        JwtAlgorithm.PS384 or JwtAlgorithm.RS384 or JwtAlgorithm.ES384 or JwtAlgorithm.HS384 => HashAlgorithmName.SHA384,
        JwtAlgorithm.PS512 or JwtAlgorithm.RS512 or JwtAlgorithm.ES512 or JwtAlgorithm.HS512 => HashAlgorithmName.SHA512,
        _ => throw new SignatureSettingsException("Choose one of the listed algorithms.")
    };

    internal static RSASignaturePadding Padding(this JwtAlgorithm algorithm) =>
        algorithm <= JwtAlgorithm.PS512 ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1;

    internal static byte[] Hmac(HashAlgorithmName hash, byte[] secret, byte[] data) =>
        hash == HashAlgorithmName.SHA256 ? HMACSHA256.HashData(secret, data)
        : hash == HashAlgorithmName.SHA384 ? HMACSHA384.HashData(secret, data) : HMACSHA512.HashData(secret, data);

    /// <summary>A secret for HMAC has at least as many bytes as the hash. RFC 7518, section 3.2.</summary>
    internal static byte[] Secret(JwtAlgorithm algorithm, string? text, SecretEncoding encoding)
    {
        byte[] secret = SecretText.Decode(text, encoding);
        int least = algorithm switch { JwtAlgorithm.HS256 => 32, JwtAlgorithm.HS384 => 48, _ => 64 };
        return secret.Length >= least ? secret
            : throw new SignatureSettingsException($"The shared secret for {algorithm} needs at least {least} bytes.");
    }

    internal static bool Fits(this JwtAlgorithm algorithm, RSA key) =>
        !algorithm.IsSecret() && !algorithm.IsCurve() && key.KeySize is >= 2048 and <= 8192;

    // Each algorithm belongs to one curve. RFC 7518, section 3.4.
    internal static bool Fits(this JwtAlgorithm algorithm, ECDsa key)
    {
        if (!algorithm.IsCurve()) return false;
        var (size, names) = algorithm switch
        {
            JwtAlgorithm.ES256 => (256, new[] { "1.2.840.10045.3.1.7", "nistP256", "ECDSA_P256" }),
            JwtAlgorithm.ES384 => (384, new[] { "1.3.132.0.34", "nistP384", "ECDSA_P384" }),
            _ => (521, new[] { "1.3.132.0.35", "nistP521", "ECDSA_P521" })
        };
        // Windows can leave out the number of the curve.
        var curve = key.ExportParameters(false).Curve;
        return key.KeySize == size && curve.IsNamed && (names.Contains(curve.Oid.Value) || names.Contains(curve.Oid.FriendlyName));
    }
}

/// <summary>A public key that the author trusts, from a PEM text or a JSON Web Key.</summary>
internal sealed class JwtPublicKey(RSAParameters? rsa, ECParameters? curve, string? id = null, string? algorithm = null)
{
    internal string? Id { get; } = id;

    internal bool Verify(JwtAlgorithm wanted, byte[] data, byte[] signature) => Check(wanted,
        key => key.VerifyData(data, signature, wanted.Hash(), wanted.Padding()),
        // The default of .NET is the form with two numbers of a fixed length that RFC 7518 asks for.
        key => signature.Length == (key.KeySize + 7) / 8 * 2 && key.VerifyData(data, signature, wanted.Hash()));

    /// <summary>Whether the key can check this algorithm at all, by its kind, size, curve and own algorithm.</summary>
    internal bool Fits(JwtAlgorithm wanted) => Check(wanted, _ => true, _ => true);

    private bool Check(JwtAlgorithm wanted, Func<RSA, bool> withRsa, Func<ECDsa, bool> withCurve)
    {
        if (algorithm != null && algorithm != wanted.ToString()) return false;
        try
        {
            if (rsa is { } numbers)
            {
                // With the exponent 1 a signature is only the padded hash, so everyone could make one.
                if (new BigInteger(numbers.Exponent, isUnsigned: true, isBigEndian: true) <= 1) return false;
                using var key = RSA.Create(numbers);
                return wanted.Fits(key) && withRsa(key);
            }
            using var point = ECDsa.Create(curve!.Value);
            return wanted.Fits(point) && withCurve(point);
        }
        // Each system throws something else for a key that it cannot use. Such a key verifies nothing and hides no other key of the set.
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return false; }
    }

    internal static JwtPublicKey FromPem(string text)
    {
        const string message = "The public key is not a usable PEM public key or JSON Web Key Set.";
        if (text.Contains("PRIVATE KEY", StringComparison.Ordinal))
            throw new SignatureSettingsException("Pass only the public key. A private key does not belong in this step.");
        try
        {
            using var key = RSA.Create();
            key.ImportFromPem(text);
            return new(key.ExportParameters(false), null);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { }
        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(text);
            return new(null, key.ExportParameters(false));
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { throw new SignatureSettingsException(message); }
    }
}

/// <summary>The usable public signature keys of a JSON Web Key Set. RFC 7517.</summary>
internal sealed class JwtKeySet(JwtPublicKey[] keys)
{
    private const int MaxKeys = 100;

    internal JwtPublicKey[] Keys { get; } = keys;

    /// <summary>Whether the set names this key. A key without an ID is a candidate for each token, but not its name.</summary>
    internal bool Knows(string? id) => id != null && Keys.Any(key => key.Id == id);

    internal bool Verify(JwtToken token) => Verify(token.Algorithm, token.KeyId, token.Data, token.Signature);

    internal bool Verify(JwtAlgorithm algorithm, string? id, byte[] data, byte[] signature) =>
        Keys.Any(key => (id == null || key.Id == null || key.Id == id) && key.Verify(algorithm, data, signature));

    /// <summary>Read a set or a single key. Keys for encryption, shared secrets and unknown types are left out.</summary>
    internal static JwtKeySet? Parse(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            JsonElement[] items = root.TryGetProperty("keys", out var list) ? [.. list.EnumerateArray()] : [root];
            if (items.Length > MaxKeys) return null;
            var keys = items.Select(Read).OfType<JwtPublicKey>().ToArray();
            return keys.Length == 0 ? null : new(keys);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return null; }
    }

    private static JwtPublicKey? Read(JsonElement key)
    {
        if (key.ValueKind != JsonValueKind.Object) return null;
        string? Text(string name) => key.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        byte[] Number(string name) => SecretText.Base64Url(Text(name) ?? "") is { Length: > 0 and <= 1024 } bytes ? bytes : throw new FormatException();
        try
        {
            if (Text("use") is { } use && use != "sig") return null;
            if (key.TryGetProperty("key_ops", out var uses) && !uses.EnumerateArray().Any(item => item.GetString() == "verify")) return null;
            switch (Text("kty"))
            {
                case "RSA":
                    byte[] exponent = Number("e");
                    if (exponent.Length > 8) return null;
                    return new(new RSAParameters { Modulus = Number("n"), Exponent = exponent }, null, Text("kid"), Text("alg"));
                case "EC":
                    (ECCurve Curve, int Length)? kind = Text("crv") switch
                    {
                        "P-256" => (ECCurve.NamedCurves.nistP256, 32), "P-384" => (ECCurve.NamedCurves.nistP384, 48),
                        "P-521" => (ECCurve.NamedCurves.nistP521, 66), _ => null
                    };
                    var point = new ECPoint { X = Number("x"), Y = Number("y") };
                    // Both numbers have the full length, also with zeros at the start. RFC 7518, section 6.2.1.
                    if (kind is not { } known || point.X.Length != known.Length || point.Y.Length != known.Length) return null;
                    return new(null, new ECParameters { Curve = known.Curve, Q = point }, Text("kid"), Text("alg"));
                default: return null;
            }
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return null; }
    }
}
