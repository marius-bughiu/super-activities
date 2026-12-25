using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Super.Cli.Policies;
using Super.Shared;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class SignedDocumentTests : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes(PolicyFixture.Payload(new { }));
    private string Pin => SignedDocument.PinOf(_key);
    private string Document => PolicySigner.Sign(Payload, _key);

    public void Dispose() => _key.Dispose();

    private static string Reason(string document, params string[] pins) =>
        Assert.Throws<PolicyException>(() => SignedDocument.Verify(document, pins)).Reason;

    /// <summary>Sign a document with another header, so that only the header can be the reason for a rejection.</summary>
    private string WithHeader(Action<JsonObject> change)
    {
        var parts = Document.Split('.');
        var header = JsonNode.Parse(Convert.FromBase64String(Pad(parts[0])))!.AsObject();
        change(header);
        return SignRaw(SignedDocument.Encode(Encoding.UTF8.GetBytes(header.ToJsonString())) + "." + parts[1]);
    }

    private string SignRaw(string input) =>
        input + "." + SignedDocument.Encode(_key.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256));

    private static string Pad(string text) => text.Replace('-', '+').Replace('_', '/').PadRight((text.Length + 3) / 4 * 4, '=');

    [Fact]
    public void APinnedKeyIsTrustedAndAnyOtherIsNot()
    {
        var document = SignedDocument.Verify("\n" + Document + "\r\n", ["0", Pin]);
        Assert.Equal(Payload, document.Payload);
        Assert.Equal((SignedDocument.Ecdsa, Pin), (document.Algorithm, document.Pin));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Equal("unknown_key", Reason(PolicySigner.Sign(Payload, other), Pin));
        Assert.Equal("unknown_key", Reason(Document));
    }

    [Fact]
    public void ACompanyCertificateHasThePinOfItsKey()
    {
        using var rsa = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=Synthetic", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var key = PolicySigner.ReadPublic(certificate.ExportCertificatePem());
        // The same value as "openssl x509 -pubkey" followed by a SHA-256 of the DER form.
        Assert.Equal(Convert.ToHexString(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo())), SignedDocument.PinOf(key), ignoreCase: true);
        Assert.Equal(SignedDocument.RsaPss, SignedDocument.Verify(PolicySigner.Sign(Payload, rsa), [SignedDocument.PinOf(key)]).Algorithm);
    }

    [Fact]
    public void AnyChangedPartBreaksTheSignature()
    {
        var parts = Document.Split('.');
        var other = SignedDocument.Encode(Encoding.UTF8.GetBytes(PolicyFixture.Payload(new { }, version: 2)));
        Assert.Equal("bad_signature", Reason($"{parts[0]}.{other}.{parts[2]}", Pin));
        var signature = Convert.FromBase64String(Pad(parts[2]));
        signature[10] ^= 1;
        Assert.Equal("bad_signature", Reason($"{parts[0]}.{parts[1]}.{SignedDocument.Encode(signature)}", Pin));
        // R and S in the ASN.1 form are no ES256 signature.
        Assert.Equal("bad_signature", Reason($"{parts[0]}.{parts[1]}." + SignedDocument.Encode(
            _key.SignData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)), Pin));
    }

    [Fact]
    public void AHeaderCannotSwitchTheCheckOff()
    {
        Assert.Equal("unsupported", Reason(WithHeader(header => header["alg"] = "none"), Pin));
        Assert.Equal("unsupported", Reason(WithHeader(header => header["alg"] = "HS256"), Pin));
        Assert.Equal("unsupported", Reason(WithHeader(header => header["alg"] = "PS256"), Pin));
        Assert.Equal("unsupported", Reason(WithHeader(header => header.Remove("alg")), Pin));
        Assert.Equal("unsupported", Reason(WithHeader(header => header["crit"] = new JsonArray("exp")), Pin));
        // A token that the same key signed for another purpose is no policy.
        Assert.Equal("unsupported", Reason(WithHeader(header => header["typ"] = "JWT"), Pin));
        Assert.Equal("malformed", Reason(WithHeader(header => header.Remove("jwk")), Pin));
        Assert.Equal("malformed", Reason(WithHeader(header => header["jwk"]!["d"] = "AA"), Pin));
        Assert.Equal("malformed", Reason(WithHeader(header => header["jwk"]!["x"] = "AA"), Pin));
        // The key is looked up nowhere else.
        Assert.Equal(Payload, SignedDocument.Verify(WithHeader(header => header["jku"] = "https://keys.example/"), [Pin]).Payload);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a.b")]
    [InlineData("a.b.c.d")]
    [InlineData("e30.e30.e30=")]
    [InlineData("e30.e31.AA")]
    [InlineData("""{"payload":"e30"}""")]
    [InlineData("e30.e30.")]
    [InlineData("W10.e30.AA")]
    [InlineData("eyJhIjoiXHVkODAwIiwidHlwIjoiXHVkODAwIn0.e30.AA")]
    public void AnythingElseIsMalformed(string document) => Assert.Equal("malformed", Reason(document, Pin));

    [Fact]
    public void TwoMembersWithOneNameAndLargeDocumentsAreRejected()
    {
        var header = "{\"alg\":\"ES256\",\"alg\":\"none\",\"typ\":\"super-policy+jws\"}";
        Assert.Equal("malformed", Reason(SignRaw(SignedDocument.Encode(Encoding.UTF8.GetBytes(header)) + ".e30"), Pin));
        Assert.Equal("too_large", Reason(new string('a', SignedDocument.MaxLength + 1), Pin));
        using var small = RSA.Create(1024);
        Assert.Throws<InvalidDataException>(() => PolicySigner.Sign(Payload, small));
        using var curve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Assert.Throws<InvalidDataException>(() => PolicySigner.Sign(Payload, curve));
    }

    [Fact]
    public void AKeyServiceCanReturnEitherFormOfTheSignature()
    {
        var input = PolicySigner.Prepare(Payload, _key);
        var bytes = Encoding.ASCII.GetBytes(input);
        // Leading zeros and sign bytes change the length of the ASN.1 numbers from one signature to the next.
        for (int i = 0; i < 100; i++)
        {
            var signature = _key.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            Assert.Equal(Payload, SignedDocument.Verify(PolicySigner.Complete(input + "\n", signature), [Pin]).Payload);
        }
        Assert.Equal(Payload, SignedDocument.Verify(PolicySigner.Complete(input, _key.SignData(bytes, HashAlgorithmName.SHA256)), [Pin]).Payload);
        Assert.Equal("bad_signature", Assert.Throws<PolicyException>(() => PolicySigner.Complete(input, new byte[64])).Reason);
        Assert.Equal("bad_signature", Assert.Throws<PolicyException>(() => PolicySigner.Complete(input, [0x30, 0x80])).Reason);
    }
}
