using System.Formats.Asn1;
using System.Net.Http.Headers;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Super.Shared;

/// <summary>
/// Signs a SHA-256 digest with one key. With the remote signers this process sends the digest and gets the
/// signature, so it never holds the key. docs/audit-trail.md describes the contract.
/// </summary>
internal interface IDigestSigner
{
    /// <summary>The exact version of the key, for a person who looks for its public half.</summary>
    string KeyId { get; }
    SignatureAlgorithm Algorithm { get; }
    /// <summary>An ES256 signature is r and s with 32 bytes each. A PS256 signature uses a 32-byte salt.</summary>
    Task<byte[]> SignAsync(byte[] digest, CancellationToken cancellation);
}

/// <summary>The approved algorithms, with their names from RFC 7518.</summary>
internal enum SignatureAlgorithm { ES256, PS256 }

/// <summary>A key in Azure Key Vault or Managed HSM. The identity needs keys/sign on this key and nothing else.</summary>
internal sealed class KeyVaultSigner : IDigestSigner
{
    private const string Version = "2025-07-01";
    private readonly HttpClient _client;
    private readonly AzureCredential _credential;
    private readonly Uri _key;
    private readonly string _resource;

    internal KeyVaultSigner(HttpClient client, AzureCredential credential, string key, SignatureAlgorithm algorithm)
    {
        // An address without a version would follow a rotation, and the record would not say which key signed.
        if (!Regex.IsMatch(key, @"\Ahttps://[a-z0-9-]+(\.[a-z0-9-]+){2,}/keys/[A-Za-z0-9-]{1,127}/[0-9a-f]{32}\z"))
            throw new FormatException("Supply the full identifier of one version of a Key Vault key.");
        (_client, _credential, _key, Algorithm) = (client, credential, new Uri(key), algorithm);
        // vault.azure.net, or the same domain in another cloud.
        _resource = "https://" + _key.Host[(_key.Host.IndexOf('.') + 1)..];
    }

    public string KeyId => _key.AbsoluteUri;
    public SignatureAlgorithm Algorithm { get; }

    public async Task<byte[]> SignAsync(byte[] digest, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_key.AbsoluteUri}/sign?api-version={Version}")
        {
            Content = CloudJson.Content(new { alg = Algorithm.ToString(), value = Base64Url(digest) }, "application/json")
        };
        request.Headers.Authorization = new("Bearer", await _credential.TokenAsync(_resource, cancellation).ConfigureAwait(false));
        var reply = await CloudJson.SendAsync(_client, request, cancellation).ConfigureAwait(false);
        if (!string.Equals(reply.GetProperty("kid").GetString(), KeyId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Key Vault used another key.");
        string value = reply.GetProperty("value").GetString()!.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(value.PadRight((value.Length + 3) / 4 * 4, '='));
    }

    private static string Base64Url(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>An asymmetric key in AWS KMS. The identity needs kms:Sign on this key and nothing else.</summary>
internal sealed class KmsSigner : IDigestSigner
{
    private readonly HttpClient _client;
    private readonly AwsCredential _credential;
    private readonly string _region;

    internal KmsSigner(HttpClient client, AwsCredential credential, string key, SignatureAlgorithm algorithm)
    {
        // An alias can move to another key, so accept only the ARN of a key.
        var arn = Regex.Match(key, @"\Aarn:aws[a-z-]*:kms:([a-z0-9-]+):[0-9]{12}:key/[A-Za-z0-9-]{1,64}\z");
        if (!arn.Success) throw new FormatException("Supply the ARN of a KMS key.");
        (_client, _credential, KeyId, Algorithm, _region) = (client, credential, key, algorithm, arn.Groups[1].Value);
    }

    public string KeyId { get; }
    public SignatureAlgorithm Algorithm { get; }

    public async Task<byte[]> SignAsync(byte[] digest, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, AwsSignature.Endpoint("kms", _region) + "/")
        {
            Content = CloudJson.Content(new
            {
                KeyId, Message = Convert.ToBase64String(digest), MessageType = "DIGEST",
                SigningAlgorithm = Algorithm == SignatureAlgorithm.ES256 ? "ECDSA_SHA_256" : "RSASSA_PSS_SHA_256"
            }, "application/x-amz-json-1.1")
        };
        request.Headers.Add("X-Amz-Target", "TrentService.Sign");
        await _credential.SignAsync(request, _region, "kms", cancellation).ConfigureAwait(false);
        var reply = await CloudJson.SendAsync(_client, request, cancellation).ConfigureAwait(false);
        if (reply.GetProperty("KeyId").GetString() != KeyId) throw new InvalidOperationException("KMS used another key.");
        byte[] signature = Convert.FromBase64String(reply.GetProperty("Signature").GetString()!);
        return Algorithm == SignatureAlgorithm.ES256 ? Fixed(signature) : signature;
    }

    // KMS returns an ASN.1 sequence of r and s. Everything else here uses 32 bytes for each.
    private static byte[] Fixed(byte[] signature)
    {
        var sequence = new AsnReader(signature, AsnEncodingRules.DER).ReadSequence();
        var result = new byte[64];
        for (int at = 0; at < 64; at += 32)
        {
            var part = sequence.ReadInteger();
            int size = part.GetByteCount(isUnsigned: true);
            part.TryWriteBytes(result.AsSpan(at + 32 - size, size), out _, isUnsigned: true, isBigEndian: true);
        }
        return result;
    }
}

/// <summary>A certificate on this machine. Any code that runs as the same user can sign with it, so it proves less.</summary>
internal sealed class CertificateSigner : IDigestSigner
{
    private readonly X509Certificate2 _certificate;

    /// <summary>Keep a certificate with a private key for the rest of the process.</summary>
    internal CertificateSigner(X509Certificate2 certificate)
    {
        _certificate = certificate;
        using var ec = certificate.GetECDsaPrivateKey();
        using var rsa = certificate.GetRSAPrivateKey();
        Algorithm = (ec, rsa) switch
        {
            ({ } key, _) when CheckpointSignature.IsP256(key) => SignatureAlgorithm.ES256,
            (_, { KeySize: >= 2048 }) => SignatureAlgorithm.PS256,
            _ => throw new FormatException("Use a certificate with a P-256 key or an RSA key of at least 2048 bits.")
        };
        KeyId = "certificate:sha256:" + certificate.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant();
    }

    internal static CertificateSigner Open(string thumbprint, bool machine)
    {
        using var store = new X509Store(StoreName.My, machine ? StoreLocation.LocalMachine : StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        var found = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
        return found.Count == 1 ? new(found[0]) : throw new FormatException("Find exactly one certificate.");
    }

    public string KeyId { get; }
    public SignatureAlgorithm Algorithm { get; }

    public Task<byte[]> SignAsync(byte[] digest, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var ec = _certificate.GetECDsaPrivateKey();
        if (ec != null) return Task.FromResult(ec.SignHash(digest));
        using var rsa = _certificate.GetRSAPrivateKey()!;
        return Task.FromResult(rsa.SignHash(digest, HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
    }
}

/// <summary>Small JSON calls. An error names the status only, because a body can repeat account details.</summary>
internal static class CloudJson
{
    private const int Limit = 128 * 1024;

    internal static ByteArrayContent Content(object body, string type)
    {
        var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return content;
    }

    internal static async Task<JsonElement> SendAsync(HttpClient client, HttpRequestMessage request, CancellationToken cancellation)
    {
        using var document = JsonDocument.Parse(await ReadAsync(client, request, cancellation).ConfigureAwait(false));
        return document.RootElement.Clone();
    }

    internal static async Task<byte[]> ReadAsync(HttpClient client, HttpRequestMessage request, CancellationToken cancellation)
    {
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("The service rejected the request.", null, response.StatusCode);
        using var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        var body = new MemoryStream();
        var buffer = new byte[8192];
        for (int count; (count = await stream.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0;)
        {
            if (body.Length + count > Limit) throw new InvalidOperationException("The service sent too much.");
            body.Write(buffer, 0, count);
        }
        return body.ToArray();
    }
}
