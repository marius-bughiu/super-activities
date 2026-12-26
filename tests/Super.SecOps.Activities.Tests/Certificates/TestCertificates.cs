using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Super.SecOps.Activities.Tests;

/// <summary>Creates certificates in memory. No test installs one, except in a store of its own on Windows.</summary>
internal static class TestCertificates
{
    internal const string ServerAuth = "1.3.6.1.5.5.7.3.1";
    internal const string ClientAuth = "1.3.6.1.5.5.7.3.2";
    internal const string Host = "shop.example";

    internal static X509Certificate2 Authority(string name, X509Certificate2? issuer = null, int start = -30, int end = 300)
    {
        using var key = RSA.Create(2048);
        // The name differs in each test, so that Windows does not find an issuer of another one.
        var request = new CertificateRequest($"CN={name} {Guid.NewGuid():N}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return Sign(request, key, issuer, start, end);
    }

    /// <summary>A certificate with the name of an authority and a new key, signed with the key that it had before.</summary>
    internal static X509Certificate2 Renew(X509Certificate2 old)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(old.SubjectName, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(old, true, false));
        return Sign(request, key, old, -5, 90);
    }

    internal static X509Certificate2 Server(X509Certificate2? issuer, int start = -5, int end = 90, string name = Host, string usage = ServerAuth, string? issuerUrl = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        Describe(request, name, usage, issuerUrl);
        return Sign(request, key, issuer, start, end);
    }

    internal static void Describe(CertificateRequest request, string name, string usage, string? issuerUrl = null)
    {
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new(usage) }, false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name);
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        if (issuerUrl is not null)
            request.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(null, [issuerUrl]));
    }

    private static X509Certificate2 Sign(CertificateRequest request, RSA key, X509Certificate2? issuer, int start, int end)
    {
        var now = DateTimeOffset.UtcNow;
        if (issuer is null) return Usable(request.CreateSelfSigned(now.AddDays(start), now.AddDays(end)));
        // Certificates from this method have their own start, which can be before that of the issuer.
        using var signed = request.Create(issuer.SubjectName, X509SignatureGenerator.CreateForRSA(issuer.GetRSAPrivateKey()!, RSASignaturePadding.Pkcs1),
            now.AddDays(start), now.AddDays(end), RandomNumberGenerator.GetBytes(16));
        return Usable(signed.CopyWithPrivateKey(key));
    }

    /// <summary>Schannel cannot use a key that exists only in memory. A PFX file gives it a temporary key container.</summary>
    private static X509Certificate2 Usable(X509Certificate2 certificate)
    {
        if (!OperatingSystem.IsWindows()) return certificate;
        using (certificate)
        {
            var pfx = certificate.Export(X509ContentType.Pkcs12);
#if NET9_0_OR_GREATER
            return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.Exportable);
#else
            return new X509Certificate2(pfx, (string?)null, X509KeyStorageFlags.Exportable);
#endif
        }
    }

    /// <summary>The same certificate without its private key.</summary>
    internal static X509Certificate2 Public(X509Certificate2 certificate) => Load(certificate.RawData);

    internal static X509Certificate2 Load(byte[] bytes)
    {
#if NET9_0_OR_GREATER
        return X509CertificateLoader.LoadCertificate(bytes);
#else
        return new X509Certificate2(bytes);
#endif
    }
}
