using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using NuGet.Configuration;
using NuGet.Packaging;
using NuGet.Packaging.Signing;
using Super.Cli.Sbom;
using Super.Extensions;
using HashAlgorithmName = NuGet.Common.HashAlgorithmName;

namespace Super.Cli.Dependencies;

internal enum SignatureState { Unsigned, Signed, Invalid }

// Kind: author or repository
// Repository: The feed that a repository signature names
// Problem: Why the certificate is not trusted, or null
internal sealed record PackageSigner(string Kind, string Fingerprint, Uri? Repository, bool Listed, string? Problem);

internal sealed record PackageSignature(SignatureState State, IReadOnlyList<PackageSigner> Signers)
{
    /// <summary>At least one signature is from a trusted signer of the NuGet configuration, with a trusted certificate.</summary>
    internal bool Trusted => Signers.Any(signer => signer is { Listed: true, Problem: null });
}

/// <summary>
/// Checks a package the way NuGet does before the Robot installs it: the content matches the signature, and the
/// certificate is in trustedSigners. It never uses the network, so it does not ask whether a certificate was revoked.
/// </summary>
/// <param name="trusted">The signers of the NuGet configuration.</param>
/// <param name="now">When the certificates must be valid. The default is the current time.</param>
/// <param name="timeRoots">Who may vouch for a timestamp authority. The default is the list that NuGet uses.</param>
internal sealed class SignatureCheck(IReadOnlyList<TrustedSignerItem> trusted, DateTimeOffset? now = null, X509Certificate2Collection? timeRoots = null)
{
    private const string CodeSigning = "1.3.6.1.5.5.7.3.3";
    private const string TimeStamping = "1.3.6.1.5.5.7.3.8";
    private const string TimestampToken = "1.2.840.113549.1.9.16.2.14";
    // NuGet itself has no limit. Real signatures are below 30 KB.
    private const int MaxSignature = 4 * 1024 * 1024;

    private static readonly Lazy<X509Certificate2Collection> CodeRoots = new(() => Roots("codesignctl.pem"));
    private static readonly Lazy<X509Certificate2Collection> TimeRoots = new(() => Roots("timestampctl.pem"));

    internal async Task<PackageSignature> CheckAsync(string file, CancellationToken token)
    {
        try
        {
            using var reader = new PackageArchiveReader(file);
            if (!await reader.IsSignedAsync(token)) return new(SignatureState.Unsigned, []);
            if (reader.GetEntry(SigningSpecifications.V1.SignaturePath) is not { Length: <= MaxSignature }) return new(SignatureState.Invalid, []);
            if (await reader.GetPrimarySignatureAsync(token) is not { } primary) return new(SignatureState.Invalid, []);
            await reader.ValidateIntegrityAsync(primary.SignatureContent, token);
            // The signature covers the hash of the content that was compared above.
            primary.SignerInfo.CheckSignature(verifySignatureOnly: true);
            var certificates = primary.SignedCms.Certificates;
            var signers = new List<PackageSigner> { Signer(primary, primary as IRepositorySignature, certificates) };
            if (RepositoryCountersignature.GetRepositoryCountersignature(primary) is { } counter)
            {
                counter.SignerInfo.CheckSignature(verifySignatureOnly: true);
                signers.Add(Signer(counter, counter, certificates));
            }
            return new(SignatureState.Signed, signers);
        }
        catch (Exception error) when (error is not OperationCanceledException && !ExceptionGuard.IsFatal(error))
        {
            // The parsers throw many types for damaged input. All mean that the signature proves nothing.
            return new(SignatureState.Invalid, []);
        }
    }

    private PackageSigner Signer(Signature signature, IRepositorySignature? repository, X509Certificate2Collection certificates)
    {
        var entries = trusted.SelectMany(signer => signer.Certificates, (signer, certificate) => (Signer: signer, Certificate: certificate))
            .Where(entry => Fingerprint(signature, entry.Certificate.HashAlgorithm).Equals(entry.Certificate.Fingerprint, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        bool listed = entries.Any(entry => entry.Signer is RepositoryItem == repository is not null
            && (entry.Signer is not RepositoryItem item || Covers(item, repository!)));
        // NuGet takes the strictest value of all entries with this certificate, also of another signer.
        bool allowUntrustedRoot = listed && entries.All(entry => entry.Certificate.AllowUntrustedRoot);
        return new(repository == null ? "author" : "repository", Fingerprint(signature, HashAlgorithmName.SHA256).ToLowerInvariant(),
            repository?.V3ServiceIndexUrl, listed, Problem(signature.SignerInfo, certificates, allowUntrustedRoot));
    }

    // NuGet compares the owners and not the address. Two feeds can share a certificate, and the entry names only one.
    private static bool Covers(RepositoryItem item, IRepositorySignature signature) =>
        signature.V3ServiceIndexUrl is { } index && NuGetConfiguration.SameFeed(item.ServiceIndex, index.AbsoluteUri)
        && (item.Owners is not { Count: > 0 } owners || owners.Intersect(signature.PackageOwners ?? []).Any());

    private static string Fingerprint(Signature signature, HashAlgorithmName algorithm) =>
        signature.GetSigningCertificateFingerprint(algorithm);

    private string? Problem(SignerInfo signer, X509Certificate2Collection certificates, bool allowUntrustedRoot)
    {
        if (signer.Certificate is not { } certificate) return "the certificate is missing";
        var flags = Chain(certificate, certificates, CodeSigning, SignedAt(signer) ?? now ?? DateTimeOffset.UtcNow, CodeRoots.Value);
        if (allowUntrustedRoot) flags &= ~(X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain);
        return flags switch
        {
            X509ChainStatusFlags.NoError => null,
            _ when (flags & X509ChainStatusFlags.NotTimeValid) != 0 => "the certificate has expired and no trusted timestamp proves when it signed",
            _ when (flags & (X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain)) != 0 =>
                "this computer does not trust the issuer of the certificate",
            _ => "the certificate is not valid for signing packages"
        };
    }

    // A signature stays valid after its certificate expires if a trusted timestamp proves that it is older.
    private DateTimeOffset? SignedAt(SignerInfo signer)
    {
        foreach (var attribute in signer.UnsignedAttributes)
            if (attribute.Oid.Value == TimestampToken && attribute.Values.Count > 0
                && Rfc3161TimestampToken.TryDecode(attribute.Values[0].RawData, out var token, out _)
                && token.VerifySignatureForSignerInfo(signer, out var certificate)
                && Chain(certificate, token.AsSignedCms().Certificates, TimeStamping, token.TokenInfo.Timestamp, timeRoots ?? TimeRoots.Value) == X509ChainStatusFlags.NoError)
                return token.TokenInfo.Timestamp;
        return null;
    }

    // An organization can add its own root to the system store, so that store counts as well.
    private static X509ChainStatusFlags Chain(X509Certificate2 certificate, X509Certificate2Collection others, string purpose,
        DateTimeOffset time, X509Certificate2Collection roots)
    {
        var flags = Build(certificate, others, purpose, time, roots);
        return roots.Count > 0 && (flags & (X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain)) != 0
            ? Build(certificate, others, purpose, time, []) : flags;
    }

    private static X509ChainStatusFlags Build(X509Certificate2 certificate, X509Certificate2Collection others, string purpose,
        DateTimeOffset time, X509Certificate2Collection roots)
    {
        using var chain = new X509Chain();
        var policy = chain.ChainPolicy;
        policy.ApplicationPolicy.Add(new Oid(purpose));
        policy.ExtraStore.AddRange(others);
        policy.VerificationTime = time.LocalDateTime;
        // A certificate can name any address for its issuer and its revocation list. Follow none of them.
        policy.DisableCertificateDownloads = true;
        policy.RevocationMode = X509RevocationMode.NoCheck;
        if (roots.Count > 0)
        {
            policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            policy.CustomTrustStore.AddRange(roots);
        }
        chain.Build(certificate);
        return chain.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (all, status) => all | status.Status);
    }

    // Windows trusts code signing roots itself. Other systems do not have such a list, so the .NET SDK
    // ships the one that NuGet uses there.
    private static X509Certificate2Collection Roots(string name)
    {
        var roots = new X509Certificate2Collection();
        if (OperatingSystem.IsWindows()) return roots;
        try
        {
            var dotnet = new FileInfo(ProgramPath.Find("dotnet"));
            string folder = (dotnet.ResolveLinkTarget(returnFinalTarget: true) as FileInfo ?? dotnet).DirectoryName!;
            var file = Directory.EnumerateDirectories(Path.Combine(folder, "sdk"))
                .Select(sdk => new FileInfo(Path.Combine(sdk, "trustedroots", name)))
                .Where(candidate => candidate.Exists).MaxBy(candidate => candidate.LastWriteTimeUtc);
            if (file != null) roots.ImportFromPemFile(file.FullName);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException
            or System.ComponentModel.Win32Exception)
        {
            // Without the list the system store decides, which reports the issuer as not trusted.
        }
        return roots;
    }
}
