using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace Super.Extensions.Tests;

/// <summary>A small RFC 3161 authority with a CA of its own.</summary>
internal sealed class TimestampAuthority : IDisposable
{
    private const string Sha256 = "2.16.840.1.101.3.4.2.1";
    private readonly X509Certificate2 _root, _signer;
    internal DateTimeOffset Time { get; init; } = DateTimeOffset.UtcNow;

    /// <param name="issuer">
    /// The address of a certificate between the root and the signer. The token does not have that one, so nobody can
    /// check the signer without a download.
    /// </param>
    internal TimestampAuthority(string? issuer = null)
    {
        var (from, to) = (DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(2));
        using var rootKey = RSA.Create(2048);
        var root = new CertificateRequest("CN=Sample timestamp root", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        root.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        _root = root.CreateSelfSigned(from, to);
        using var middleKey = RSA.Create(2048);
        var middle = new CertificateRequest("CN=Sample timestamp issuer", middleKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        middle.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var between = middle.Create(_root, from, to, [1, 2]);
        using var parent = between.CopyWithPrivateKey(middleKey);
        using var key = RSA.Create(2048);
        var signer = new CertificateRequest("CN=Sample timestamp signer", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        signer.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.8")], critical: true));
        if (issuer != null) signer.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(null, [issuer]));
        using var issued = signer.Create(issuer == null ? _root : parent, from, to, [1, 2, 3]);
        _signer = issued.CopyWithPrivateKey(key);
    }

    internal string Pem => _root.ExportCertificatePem();

    /// <summary>Answer an encoded request.</summary>
    internal byte[] Reply(byte[] query)
    {
        if (!Rfc3161TimestampRequest.TryDecode(query, out var request, out _)) throw new FormatException("Expected a timestamp request.");
        return Reply(request.GetMessageHash().ToArray(), request.GetNonce()?.ToArray());
    }

    internal byte[] Reply(byte[] digest, byte[]? nonce)
    {
        var reply = new AsnWriter(AsnEncodingRules.DER);
        using (reply.PushSequence())
        {
            using (reply.PushSequence()) reply.WriteInteger(0);
            reply.WriteEncodedValue(Token(digest, nonce));
        }
        return reply.Encode();
    }

    internal byte[] Token(byte[] digest, byte[]? nonce = null)
    {
        var info = new AsnWriter(AsnEncodingRules.DER);
        using (info.PushSequence())
        {
            info.WriteInteger(1);
            info.WriteObjectIdentifier("1.3.6.1.4.1.99999.1");
            using (info.PushSequence())
            {
                using (info.PushSequence()) info.WriteObjectIdentifier(Sha256);
                info.WriteOctetString(digest);
            }
            info.WriteInteger(42);
            info.WriteGeneralizedTime(Time, omitFractionalSeconds: true);
            if (nonce != null) info.WriteInteger(nonce);
        }
        // The token has to name its certificate (RFC 5816).
        var id = new AsnWriter(AsnEncodingRules.DER);
        using (id.PushSequence())
        using (id.PushSequence())
        using (id.PushSequence())
            id.WriteOctetString(SHA256.HashData(_signer.RawData));
        var cms = new SignedCms(new ContentInfo(new Oid("1.2.840.113549.1.9.16.1.4"), info.Encode()));
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, _signer) { DigestAlgorithm = new Oid(Sha256), IncludeOption = X509IncludeOption.EndCertOnly };
        signer.SignedAttributes.Add(new AsnEncodedData(new Oid("1.2.840.113549.1.9.16.2.47"), id.Encode()));
        cms.ComputeSignature(signer);
        return cms.Encode();
    }

    public void Dispose()
    {
        _signer.Dispose();
        _root.Dispose();
    }
}
