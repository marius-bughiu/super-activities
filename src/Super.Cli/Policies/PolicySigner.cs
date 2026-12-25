using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Super.Shared;

namespace Super.Cli.Policies;

/// <summary>Creates the documents that <see cref="SignedDocument"/> reads.</summary>
internal static class PolicySigner
{
    internal static string Sign(byte[] payload, AsymmetricAlgorithm key)
    {
        var input = Prepare(payload, key);
        var bytes = Encoding.ASCII.GetBytes(input);
        return Complete(input, key is ECDsa ec ? ec.SignData(bytes, HashAlgorithmName.SHA256)
            : ((RSA)key).SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
    }

    /// <summary>The exact text to sign. It holds the public key, so the key has to be known before.</summary>
    internal static string Prepare(byte[] payload, AsymmetricAlgorithm key)
    {
        string algorithm;
        Dictionary<string, string> jwk;
        switch (key)
        {
            case ECDsa { KeySize: 256 } ec when ec.ExportParameters(false) is { Curve.IsNamed: true } point && point.Curve.Oid.Value == "1.2.840.10045.3.1.7":
                algorithm = SignedDocument.Ecdsa;
                jwk = new() { ["kty"] = "EC", ["crv"] = "P-256", ["x"] = SignedDocument.Encode(point.Q.X!), ["y"] = SignedDocument.Encode(point.Q.Y!) };
                break;
            case RSA { KeySize: >= 2048 and <= 8192 } rsa:
                var numbers = rsa.ExportParameters(false);
                algorithm = SignedDocument.RsaPss;
                jwk = new() { ["kty"] = "RSA", ["n"] = SignedDocument.Encode(numbers.Modulus!), ["e"] = SignedDocument.Encode(numbers.Exponent!) };
                break;
            default: throw new InvalidDataException("Use a P-256 key that names its curve, or an RSA key with 2048 to 8192 bits.");
        }
        var header = JsonSerializer.SerializeToUtf8Bytes(new { alg = algorithm, typ = SignedDocument.Type, jwk });
        return SignedDocument.Encode(header) + "." + SignedDocument.Encode(payload);
    }

    /// <summary>Add the signature and check the result as a Robot would.</summary>
    internal static string Complete(string input, byte[] signature)
    {
        input = input.Trim();
        // ES256 needs R and S with 32 bytes each. OpenSSL and most key services return the ASN.1 form.
        var candidates = new[] { signature, FromAsn1(signature) };
        PolicyException? failure = null;
        foreach (var candidate in candidates.OfType<byte[]>())
        {
            var document = input + "." + SignedDocument.Encode(candidate);
            try { SignedDocument.Open(document); return document; }
            catch (PolicyException ex) { failure ??= ex; }
        }
        throw failure!;
    }

    private static byte[]? FromAsn1(byte[] signature)
    {
        try
        {
            var sequence = new AsnReader(signature, AsnEncodingRules.DER).ReadSequence();
            var result = new byte[64];
            foreach (int end in new[] { 32, 64 })
            {
                var number = sequence.ReadInteger().ToByteArray(isUnsigned: true, isBigEndian: true);
                number.CopyTo(result, end - number.Length);
            }
            return result;
        }
        catch (Exception ex) when (ex is AsnContentException or ArgumentException or OverflowException) { return null; }
    }

    /// <summary>Read an EC or RSA private key in PEM form. The messages never repeat a part of it.</summary>
    internal static AsymmetricAlgorithm ReadPrivate(string pem, string? password) => Import(pem, key =>
    {
        if (password == null) key.ImportFromPem(pem);
        else key.ImportFromEncryptedPem(pem, password);
    }) ?? throw new InvalidDataException("Cannot read the private key. Use one EC key that names its curve or one RSA key in PEM form, and --password-env for an encrypted one.");

    /// <summary>Read a public key or a certificate in PEM form.</summary>
    internal static AsymmetricAlgorithm ReadPublic(string pem)
    {
        try
        {
            if (pem.Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal))
            {
                using var certificate = X509Certificate2.CreateFromPem(pem);
                if (((AsymmetricAlgorithm?)certificate.GetECDsaPublicKey() ?? certificate.GetRSAPublicKey()) is { } found) return found;
            }
            else if (Import(pem, key => key.ImportFromPem(pem)) is { } key) return key;
        }
        catch (CryptographicException) { }
        throw new InvalidDataException("Cannot read the public key. Use one EC key that names its curve, one RSA key or a certificate in PEM form.");
    }

    // The label of a PEM block does not always name the algorithm, so try both.
    private static AsymmetricAlgorithm? Import(string pem, Action<AsymmetricAlgorithm> import)
    {
        foreach (var create in new Func<AsymmetricAlgorithm>[] { ECDsa.Create, RSA.Create })
        {
            var key = create();
            // Some systems read the size late, and then refuse a key that spells out the numbers of its curve.
            try { import(key); _ = key.KeySize; return key; }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException or PlatformNotSupportedException) { key.Dispose(); }
        }
        return null;
    }
}
