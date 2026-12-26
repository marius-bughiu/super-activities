using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Super.SecOps.Activities;

/// <summary>Reads the public data of a certificate and checks its dates and its chain.</summary>
internal static class CertificateReader
{
    private const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";
    private const string AlternativeNames = "2.5.29.17";
    private const string IssuerKey = "2.5.29.35";

    private const X509ChainStatusFlags SignatureFlags = X509ChainStatusFlags.NotSignatureValid | X509ChainStatusFlags.CtlNotSignatureValid
        | X509ChainStatusFlags.HasWeakSignature;
    private const X509ChainStatusFlags UsageFlags = X509ChainStatusFlags.NotValidForUsage | X509ChainStatusFlags.CtlNotValidForUsage
        | X509ChainStatusFlags.InvalidBasicConstraints | X509ChainStatusFlags.InvalidNameConstraints
        | X509ChainStatusFlags.HasNotPermittedNameConstraint | X509ChainStatusFlags.HasExcludedNameConstraint;
    private const X509ChainStatusFlags KnownFlags = SignatureFlags | UsageFlags | X509ChainStatusFlags.NotTimeValid
        | X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain;

    /// <summary>Rules that make no connection. Without them the certificate could name a URL that the robot opens.</summary>
    internal static X509ChainPolicy OfflinePolicy() => new() { RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true };

    /// <param name="certificate">The certificate to read. The caller disposes it.</param>
    /// <param name="source">Text for <see cref="CertificateInfo.Source"/>.</param>
    /// <param name="now">Time of the check in UTC.</param>
    /// <param name="sent">Certificates that a server sent, or null for a certificate that is not from a server.</param>
    /// <param name="roots">Roots to trust instead of those of the system. Only tests set it.</param>
    /// <param name="found">Problems that the caller has found.</param>
    internal static CertificateInfo Read(X509Certificate2 certificate, string source, DateTime now, X509Certificate2Collection? sent = null,
        X509Certificate2Collection? roots = null, CertificateProblems found = CertificateProblems.None)
    {
        var (start, end) = Period(certificate);
        if (now > end) found |= CertificateProblems.Expired;
        if (now < start) found |= CertificateProblems.NotYetValid;
        var (problems, status, subjects) = CheckChain(certificate, now, sent, roots);
        found |= problems;
        return new()
        {
            Source = source,
            Subject = certificate.Subject,
            Names = [.. ReadNames(certificate)],
            Issuer = certificate.Issuer,
            SerialNumber = certificate.SerialNumber,
            NotBefore = start,
            NotAfter = end,
            KeyAlgorithm = certificate.PublicKey.Oid.FriendlyName ?? certificate.PublicKey.Oid.Value ?? "",
            KeySize = ReadKeySize(certificate),
            SignatureAlgorithm = certificate.SignatureAlgorithm.FriendlyName ?? certificate.SignatureAlgorithm.Value ?? "",
            Sha1Thumbprint = certificate.Thumbprint,
            Sha256Thumbprint = certificate.GetCertHashString(HashAlgorithmName.SHA256),
            HasPrivateKey = certificate.HasPrivateKey,
            Chain = subjects,
            ChainStatus = status,
            Problems = found,
            IsValid = found == CertificateProblems.None
        };
    }

    private static (CertificateProblems Problems, string Status, string[] Subjects) CheckChain(X509Certificate2 certificate, DateTime now,
        X509Certificate2Collection? sent, X509Certificate2Collection? roots)
    {
        using var chain = new X509Chain { ChainPolicy = OfflinePolicy() };
        chain.ChainPolicy.VerificationTime = now.ToLocalTime();
        if (sent is not null)
        {
            chain.ChainPolicy.ExtraStore.AddRange(sent);
            chain.ChainPolicy.ApplicationPolicy.Add(new Oid(ServerAuthentication));
        }
        if (roots is not null)
        {
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.AddRange(roots);
        }
        bool valid;
        try { valid = chain.Build(certificate); }
        catch (CryptographicException) { return (CertificateProblems.Other, "NotChecked", [certificate.Subject]); }

        var elements = chain.ChainElements.ToList();
        try
        {
            var status = Combine(chain.ChainStatus);
            foreach (var element in elements) status |= Combine(element.ChainElementStatus);
            var problems = CertificateProblems.None;
            // Read adds the problems of the certificate itself.
            if (elements.Skip(1).Any(one => !IsInDate(one.Certificate))) problems |= CertificateProblems.IssuerNotInDate;
            else if (status.HasFlag(X509ChainStatusFlags.NotTimeValid) && IsInDate(certificate)) problems |= CertificateProblems.Other;
            if (status.HasFlag(X509ChainStatusFlags.UntrustedRoot)) problems |= CertificateProblems.UntrustedRoot;
            if (status.HasFlag(X509ChainStatusFlags.PartialChain)) problems |= CertificateProblems.IncompleteChain;
            if ((status & SignatureFlags) != 0) problems |= CertificateProblems.BadSignature;
            if ((status & UsageFlags) != 0) problems |= CertificateProblems.WrongUsage;
            if (!valid && elements.Count <= 1 && HasItselfAsIssuer(certificate)
                && (problems & (CertificateProblems.UntrustedRoot | CertificateProblems.IncompleteChain)) != 0)
                problems |= CertificateProblems.SelfSigned;
            if ((status & ~KnownFlags) != 0 || !valid && status == X509ChainStatusFlags.NoError) problems |= CertificateProblems.Other;
            return (problems, status.ToString(), [.. elements.Select(one => one.Certificate.Subject)]);
        }
        finally
        {
            foreach (var element in elements) element.Certificate.Dispose();
        }

        bool IsInDate(X509Certificate2 one)
        {
            var (start, end) = Period(one);
            return now >= start && now <= end;
        }

        static X509ChainStatusFlags Combine(X509ChainStatus[] items) => items.Aggregate(X509ChainStatusFlags.NoError, (all, one) => all | one.Status);
    }

    /// <summary>
    /// An authority that changes its key can give both certificates the same name. The identifiers of the keys then
    /// differ. RFC 5280 requires them in a certificate that is not self-signed.
    /// </summary>
    private static bool HasItselfAsIssuer(X509Certificate2 certificate)
    {
        if (!certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData)) return false;
        try
        {
            string? own = certificate.Extensions.OfType<X509SubjectKeyIdentifierExtension>().FirstOrDefault()?.SubjectKeyIdentifier;
            var issuer = certificate.Extensions.FirstOrDefault(static one => one.Oid?.Value == IssuerKey);
            if (own is null || issuer is null) return true;
            var fields = new AsnReader(issuer.RawData, AsnEncodingRules.DER).ReadSequence();
            var tag = new Asn1Tag(TagClass.ContextSpecific, 0);
            return !fields.HasData || !fields.PeekTag().HasSameClassAndValue(tag) || Convert.ToHexString(fields.ReadOctetString(tag)) == own;
        }
        catch (Exception error) when (error is AsnContentException or CryptographicException) { return true; }
    }

    private static (DateTime Start, DateTime End) Period(X509Certificate2 certificate) =>
        (certificate.NotBefore.ToUniversalTime(), certificate.NotAfter.ToUniversalTime());

    private static int ReadKeySize(X509Certificate2 certificate)
    {
        try
        {
            using var rsa = certificate.GetRSAPublicKey();
            if (rsa is not null) return rsa.KeySize;
            // The method of the certificate itself returns null for a key that is only for key agreement.
            using var curve = certificate.PublicKey.GetECDsaPublicKey();
            return curve?.KeySize ?? 0;
        }
        catch (Exception error) when (error is CryptographicException or PlatformNotSupportedException) { return 0; }
    }

    /// <summary>.NET 6 has no class for this extension. RFC 5280 describes it in section 4.2.1.6.</summary>
    private static List<string> ReadNames(X509Certificate2 certificate)
    {
        var names = new List<string>();
        foreach (var extension in certificate.Extensions.Where(static one => one.Oid?.Value == AlternativeNames))
        {
            try
            {
                var list = new AsnReader(extension.RawData, AsnEncodingRules.DER).ReadSequence();
                while (list.HasData)
                {
                    var tag = list.PeekTag();
                    if (tag == new Asn1Tag(TagClass.ContextSpecific, 2))
                        names.Add(list.ReadCharacterString(UniversalTagNumber.IA5String, tag));
                    else if (tag == new Asn1Tag(TagClass.ContextSpecific, 7) && list.ReadOctetString(tag) is { Length: 4 or 16 } address)
                        names.Add(new IPAddress(address).ToString());
                    else if (tag != new Asn1Tag(TagClass.ContextSpecific, 7))
                        list.ReadEncodedValue();
                }
            }
            // The names before the damaged one stay in the list. The system checks the server name by itself.
            catch (AsnContentException) { }
        }
        return names;
    }
}
