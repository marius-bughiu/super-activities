using System.Formats.Asn1;
using System.Net;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Super.Cli.Trail;
using Super.Extensions.Tests;
using Super.Extensions;
using Super.Http.Activities;
using Super.Shared;
using Xunit;
using static Super.Audit.Activities.Tests.CloudTestData;

namespace Super.Audit.Activities.Tests;

public sealed class DigestSignerTests : IDisposable
{
    private const string VaultKey = "https://sample.vault.azure.net/keys/audit/0123456789abcdef0123456789abcdef";
    private const string KmsKey = "arn:aws:kms:eu-central-1:111122223333:key/1234abcd-12ab-34cd-56ef-1234567890ab";
    private static readonly byte[] Digest = SHA256.HashData("checkpoint"u8);
    private readonly ECDsa _ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly RSA _rsa = RSA.Create(2048);

    public void Dispose()
    {
        _ec.Dispose();
        _rsa.Dispose();
    }

    private static string Url(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [Fact]
    public async Task KeyVaultGetsTheDigestAndReturnsTheSignature()
    {
        byte[] signature = _ec.SignHash(Digest);
        var identity = new StubService((200, """{"access_token":"synthetic-token","expires_in":"3600"}"""));
        var service = new StubService((200, JsonSerializer.Serialize(new { kid = VaultKey, value = Url(signature) })));
        var signer = new KeyVaultSigner(service.Client, Azure(identity), VaultKey, SignatureAlgorithm.ES256);
        Assert.Equal(signature, await signer.SignAsync(Digest, default));
        Assert.Equal(signature, await signer.SignAsync(Digest, default));

        var (line, headers, _) = service.Requests[0];
        Assert.Equal($"POST {VaultKey}/sign?api-version=2025-07-01", line);
        Assert.Equal(("Bearer synthetic-token", "application/json"), (headers["Authorization"], headers["Content-Type"]));
        Assert.Equal(JsonSerializer.Serialize(new { alg = "ES256", value = Url(Digest) }), service.Text(0));
        Assert.Equal(VaultKey, signer.KeyId);
        // The second signature reuses the token.
        var token = Assert.Single(identity.Requests);
        Assert.Equal("GET http://169.254.169.254/metadata/identity/oauth2/token?api-version=2018-02-01&resource=https%3A%2F%2Fvault.azure.net", token.Line);
        Assert.Equal("true", token.Headers["Metadata"]);
    }

    [Fact]
    public async Task KmsGetsTheDigestAndItsSignatureIsConverted()
    {
        // KMS leaves out leading zeros, so make both numbers short enough to need padding.
        byte[] expected = [.. new byte[2], .. Enumerable.Repeat((byte)0x9A, 30), .. new byte[1], .. Enumerable.Repeat((byte)0x7B, 31)];
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(new BigInteger(expected.AsSpan(0, 32), isUnsigned: true, isBigEndian: true));
            writer.WriteInteger(new BigInteger(expected.AsSpan(32), isUnsigned: true, isBigEndian: true));
        }
        var service = new StubService((200, JsonSerializer.Serialize(new { KeyId = KmsKey, Signature = Convert.ToBase64String(writer.Encode()) })));
        var signer = new KmsSigner(service.Client, Aws, KmsKey, SignatureAlgorithm.ES256);
        Assert.Equal(expected, await signer.SignAsync(Digest, default));

        var (line, headers, _) = Assert.Single(service.Requests);
        Assert.Equal("POST https://kms.eu-central-1.amazonaws.com/", line);
        Assert.Equal(("TrentService.Sign", "application/x-amz-json-1.1", "20260319T101530Z"),
            (headers["X-Amz-Target"], headers["Content-Type"], headers["x-amz-date"]));
        Assert.StartsWith("AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/20260319/eu-central-1/kms/aws4_request, SignedHeaders=content-length;content-type;host;x-amz-date;x-amz-target,",
            headers["Authorization"]);
        Assert.Equal(JsonSerializer.Serialize(new
        {
            KeyId = KmsKey, Message = Convert.ToBase64String(Digest), MessageType = "DIGEST", SigningAlgorithm = "ECDSA_SHA_256"
        }), service.Text(0));
    }

    [Fact]
    public async Task RsaKeysUsePss()
    {
        byte[] signature = _rsa.SignHash(Digest, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        var vault = new StubService((200, JsonSerializer.Serialize(new { kid = VaultKey, value = Url(signature) })));
        Assert.Equal(signature, await new KeyVaultSigner(vault.Client, Azure(), VaultKey, SignatureAlgorithm.PS256).SignAsync(Digest, default));
        Assert.Contains("\"PS256\"", vault.Text(0));
        var kms = new StubService((200, JsonSerializer.Serialize(new { KeyId = KmsKey, Signature = Convert.ToBase64String(signature) })));
        Assert.Equal(signature, await new KmsSigner(kms.Client, Aws, KmsKey, SignatureAlgorithm.PS256).SignAsync(Digest, default));
        Assert.Contains("\"RSASSA_PSS_SHA_256\"", kms.Text(0));
    }

    [Fact]
    public async Task ASignatureOfAnotherKeyOrAnErrorIsRefusedWithoutItsText()
    {
        var other = new StubService((200, """{"kid":"https://sample.vault.azure.net/keys/other/0123456789abcdef0123456789abcdef","value":"AA"}"""));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new KeyVaultSigner(other.Client, Azure(), VaultKey, SignatureAlgorithm.ES256).SignAsync(Digest, default));
        var kms = new StubService((200, """{"KeyId":"arn:aws:kms:eu-central-1:111122223333:key/other","Signature":"AA=="}"""));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new KmsSigner(kms.Client, Aws, KmsKey, SignatureAlgorithm.ES256).SignAsync(Digest, default));

        var denied = new StubService((403, "account-details"));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => new KmsSigner(denied.Client, Aws, KmsKey, SignatureAlgorithm.ES256).SignAsync(Digest, default));
        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.DoesNotContain("account-details", error.ToString());
        var endless = new StubService((200, new string('x', 200 * 1024)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new KmsSigner(endless.Client, Aws, KmsKey, SignatureAlgorithm.ES256).SignAsync(Digest, default));
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new KmsSigner(kms.Client, Aws, KmsKey, SignatureAlgorithm.ES256).SignAsync(Digest, stopped.Token));
    }

    [Theory]
    [InlineData("https://sample.vault.azure.net/keys/audit")]
    [InlineData("http://sample.vault.azure.net/keys/audit/0123456789abcdef0123456789abcdef")]
    [InlineData("https://user@sample.vault.azure.net/keys/audit/0123456789abcdef0123456789abcdef")]
    [InlineData("https://sample.vault.azure.net/secrets/audit/0123456789abcdef0123456789abcdef")]
    [InlineData("alias/audit")]
    [InlineData("arn:aws:kms:eu-central-1:111122223333:alias/audit")]
    public void AKeyNeedsItsExactVersion(string key)
    {
        Assert.Throws<FormatException>(() => new KeyVaultSigner(new StubService().Client, Azure(), key, SignatureAlgorithm.ES256));
        Assert.Throws<FormatException>(() => new KmsSigner(new StubService().Client, Aws, key, SignatureAlgorithm.ES256));
    }

    [Fact]
    public async Task ALocalCertificateSignsWithItsOwnAlgorithm()
    {
        using var ec = new CertificateRequest("CN=Sample", _ec, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var rsa = new CertificateRequest("CN=Sample", _rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var signer = new CertificateSigner(ec);
        Assert.Equal((SignatureAlgorithm.ES256, "certificate:sha256:" + ec.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant()), (signer.Algorithm, signer.KeyId));
        Assert.True(_ec.VerifyHash(Digest, await signer.SignAsync(Digest, default)));
        signer = new CertificateSigner(rsa);
        Assert.Equal(SignatureAlgorithm.PS256, signer.Algorithm);
        Assert.True(_rsa.VerifyHash(Digest, await signer.SignAsync(Digest, default), HashAlgorithmName.SHA256, RSASignaturePadding.Pss));

        using var publicOnly = X509CertificateLoader(ec);
        Assert.Throws<FormatException>(() => new CertificateSigner(publicOnly));
        using var curve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var other = new CertificateRequest("CN=Sample", curve, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        Assert.Throws<FormatException>(() => new CertificateSigner(other));
        Assert.ThrowsAny<Exception>(() => CertificateSigner.Open(new string('0', 40), machine: false));
    }

    // secp256k1 has 256 bits too, but its signatures are no ES256.
    [Fact]
    public void AnotherCurveOfTheSameSizeIsRefused()
    {
        string key = Convert.ToBase64String(Convert.FromHexString("3056301006072A8648CE3D020106052B8104000A03420004" +
            "79BE667EF9DCBBAC55A06295CE870B07029BFCDB2DCE28D959F2815B16F81798483ADA7726A3C4655DA4FBFC0E1108A8FD17B448A68554199C47D08FFB10D4B8"));
        Assert.Throws<InvalidDataException>(() => new TrustedKey($"-----BEGIN PUBLIC KEY-----\n{key}\n-----END PUBLIC KEY-----"));
        // The other systems cannot always create such a key.
        if (!OperatingSystem.IsLinux()) return;
        using var curve = ECDsa.Create(ECCurve.CreateFromValue("1.3.132.0.10"));
        using var certificate = new CertificateRequest("CN=Sample", curve, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        Assert.Throws<FormatException>(() => new CertificateSigner(certificate));
    }

    private static X509Certificate2 X509CertificateLoader(X509Certificate2 certificate) => X509Certificate2.CreateFromPem(certificate.ExportCertificatePem());

    [Fact]
    public async Task AnApplicationSignsInWithASecretOverTheSharedTransport()
    {
        var replies = new OutboundTestServer.Replies((200, """{"access_token":"synthetic-token","token_type":"Bearer","expires_in":3600}"""));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        var credential = new AzureCredential(Trusting(server), new StubService((500, "")).Client)
        {
            Authority = server.Endpoint.GetLeftPart(UriPartial.Authority), TenantId = "contoso.example", ClientId = "app", Secret = "synthetic-secret"
        };
        credential.Validate();
        Assert.Equal("synthetic-token", await credential.TokenAsync("https://storage.azure.com", default));
        Assert.Equal("synthetic-token", await credential.TokenAsync("https://storage.azure.com", default));
        var (headers, body) = Assert.Single(replies.Requests);
        Assert.StartsWith("POST /contoso.example/oauth2/v2.0/token ", headers[0]);
        Assert.Equal(["client_id=app", "client_secret=synthetic-secret", "grant_type=client_credentials", "scope=https%3A%2F%2Fstorage.azure.com%2F.default"],
            body.Split('&').Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AnApplicationSignsInWithACertificate()
    {
        var replies = new OutboundTestServer.Replies((200, """{"access_token":"synthetic-token","token_type":"Bearer","expires_in":3600}"""));
        await using var server = new OutboundTestServer { Reply = replies.Send };
        using var certificate = new CertificateRequest("CN=Sample", _rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        string pfx = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(pfx, certificate.Export(X509ContentType.Pkcs12, "synthetic"));
            var credential = new AzureCredential(Trusting(server), new StubService((500, "")).Client)
            {
                Authority = server.Endpoint.GetLeftPart(UriPartial.Authority), TenantId = "contoso.example", ClientId = "app",
                PfxPath = pfx, PfxPassword = new NetworkCredential("", "synthetic").SecurePassword
            };
            credential.Validate();
            Assert.Equal("synthetic-token", await credential.TokenAsync("https://vault.azure.net", default));
        }
        finally { File.Delete(pfx); }
        var fields = Assert.Single(replies.Requests).Body.Split('&').Select(pair => pair.Split('=')).ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
        Assert.Equal("urn:ietf:params:oauth:client-assertion-type:jwt-bearer", fields["client_assertion_type"]);
        string[] jwt = fields["client_assertion"].Split('.');
        Assert.True(_rsa.VerifyData(Encoding.ASCII.GetBytes(jwt[0] + "." + jwt[1]), Plain(jwt[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
        Assert.DoesNotContain("PRIVATE", string.Join("", fields.Values));

        static byte[] Plain(string text) => Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight((text.Length + 3) / 4 * 4, '='));
    }

    [Fact]
    public void ASignInNeedsOneCompleteCredential()
    {
        AzureCredential With(string? tenant, string? client, string? secret, string? path = null) =>
            new(Profile, new StubService().Client) { TenantId = tenant, ClientId = client, Secret = secret, PfxPath = path };
        With(null, null, null).Validate();
        With(null, "app", null).Validate();
        With("contoso.example", "app", "synthetic-secret").Validate();
        Assert.ThrowsAny<Exception>(With(null, "app", "synthetic-secret").Validate);
        Assert.ThrowsAny<Exception>(With("contoso.example", "app", null).Validate);
        Assert.ThrowsAny<Exception>(With("contoso.example", null, "synthetic-secret").Validate);
        Assert.ThrowsAny<Exception>(With("contoso.example/x", "app", "synthetic-secret").Validate);
    }

    [Fact]
    public async Task AnInstanceRoleSignsUntilItsKeysEnd()
    {
        string Keys(string id, DateTime end) => JsonSerializer.Serialize(new { Code = "Success", AccessKeyId = id, SecretAccessKey = "synthetic", Token = "session", Expiration = end });
        var now = Now;
        var service = new StubService((200, "metadata-token"), (200, "robot-role"), (200, Keys("FIRST", Now.AddHours(1))),
            (200, "metadata-token"), (200, "robot-role"), (200, Keys("SECOND", Now.AddHours(9))));
        var credential = new AwsCredential(service.Client) { UtcNow = () => now };
        async Task<string> Sign()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://kms.eu-central-1.amazonaws.com/");
            await credential.SignAsync(request, "eu-central-1", "kms", default);
            Assert.Equal("session", Assert.Single(request.Headers.GetValues("x-amz-security-token")));
            return Assert.Single(request.Headers.GetValues("Authorization"));
        }
        Assert.Contains("Credential=FIRST/", await Sign());
        now = Now.AddMinutes(55);
        Assert.Contains("Credential=FIRST/", await Sign());
        now = Now.AddMinutes(57);
        Assert.Contains("Credential=SECOND/", await Sign());
        Assert.Equal(["PUT http://169.254.169.254/latest/api/token", "GET http://169.254.169.254/latest/meta-data/iam/security-credentials/",
            "GET http://169.254.169.254/latest/meta-data/iam/security-credentials/robot-role"], service.Requests.Take(3).Select(request => request.Line));
        Assert.Equal("300", service.Requests[0].Headers["X-aws-ec2-metadata-token-ttl-seconds"]);
        Assert.All(service.Requests.Where(request => request.Line.StartsWith("GET")), request => Assert.Equal("metadata-token", request.Headers["X-aws-ec2-metadata-token"]));
    }

    private static HttpProfile Trusting(OutboundTestServer server) => OutboundHttp.Resolve(new RunConfiguration(
        environment: name => name == RunConfiguration.Variable(SuperExtensionsSettingKeys.OutboundHttp)
            ? JsonSerializer.Serialize(new { proxyMode = "none", caBundle = server.Bundle }) : null,
        machine: () => new Dictionary<string, string>())).Profile;
}
