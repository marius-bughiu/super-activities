using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Xunit;
using static Super.Http.Activities.OAuthSigningAlgorithm;

namespace Super.Http.Activities.Tests;

public sealed class OAuthCertificateTests : IDisposable
{
    private const string ClientId = "client+ü";
    private const string Audience = "https://issuer.example/tenant/token?realm=A%2Fb";
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("super-oauth-");
    private string PathToPfx => Path.Combine(_folder.FullName, "private-fixture.pfx");

    public void Dispose() => _folder.Delete(recursive: true);

    [Theory]
    [InlineData(PS256, null)]
    [InlineData(RS256, "abc.123~-_")]
    public void LoadsProtectedPfxAndSignsAnInteroperableClientAssertion(OAuthSigningAlgorithm algorithm, string? kid)
    {
        using var source = Certificate();
        using var password = Password("local-only password");
        File.WriteAllBytes(PathToPfx, source.Export(X509ContentType.Pfx, password));
        using var loaded = LoadPfx(password);
        Assert.True(loaded.HasPrivateKey);
        Assert.Equal(source.RawData, loaded.RawData);
        var now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(5));
        long issued = now.ToUnixTimeSeconds();

        string token = OAuthCertificate.CreateAssertion(loaded, ClientId, Audience, kid, algorithm, now);
        var parts = token.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.All(parts, part => Assert.Matches("^[A-Za-z0-9_-]+$", part));
        var header = Decode(parts[0]);
        Assert.Equal(algorithm.ToString(), header.GetProperty("alg"u8).GetString());
        Assert.Equal("JWT", header.GetProperty("typ"u8).GetString());
        Assert.Equal(SHA256.HashData(source.RawData), Bytes(header.GetProperty("x5t#S256"u8).GetString()!));
        if (kid == null) Assert.False(header.TryGetProperty("kid"u8, out _));
        else Assert.Equal(kid, header.GetProperty("kid"u8).GetString());
        Assert.Equal(kid == null ? 3 : 4, header.EnumerateObject().Count());

        var claims = Decode(parts[1]);
        Assert.Equal(ClientId, claims.GetProperty("iss"u8).GetString());
        Assert.Equal(ClientId, claims.GetProperty("sub"u8).GetString());
        Assert.Equal(Audience, claims.GetProperty("aud"u8).GetString());
        Assert.Equal(issued, claims.GetProperty("iat"u8).GetInt64());
        Assert.Equal(issued, claims.GetProperty("nbf"u8).GetInt64());
        Assert.Equal(issued + 60, claims.GetProperty("exp"u8).GetInt64());
        var id = claims.GetProperty("jti"u8).GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal(7, claims.EnumerateObject().Count());
        string next = OAuthCertificate.CreateAssertion(loaded, ClientId, Audience, kid, algorithm, now);
        Assert.NotEqual(id, Decode(next.Split('.')[1]).GetProperty("jti"u8).GetGuid());

        // Verify the exact encoded segments with the original certificate's public key.
        using var verifier = source.GetRSAPublicKey()!;
        var signed = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
        var signature = Bytes(parts[2]);
        var padding = algorithm == PS256 ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1;
        Assert.True(verifier.VerifyData(signed, signature, HashAlgorithmName.SHA256, padding));
        signed[0] ^= 1;
        Assert.False(verifier.VerifyData(signed, signature, HashAlgorithmName.SHA256, padding));
    }

    [Fact]
    public void SigningChecksValidityAgainAndBoundsTheAssertionByCertificateExpiry()
    {
        using var source = Certificate();
        File.WriteAllBytes(PathToPfx, source.Export(X509ContentType.Pfx));
        using var loaded = LoadPfx();
        var end = new DateTimeOffset(loaded.NotAfter);
        string assertion = OAuthCertificate.CreateAssertion(loaded, ClientId, Audience, null, PS256, end.AddSeconds(-10));

        Assert.Equal(end.ToUnixTimeSeconds(), Decode(assertion.Split('.')[1]).GetProperty("exp"u8).GetInt64());
        Assert.Throws<ArgumentException>(() =>
            OAuthCertificate.CreateAssertion(loaded, ClientId, Audience, null, PS256, end));
        Assert.Throws<ArgumentException>(() =>
            OAuthCertificate.CreateAssertion(loaded, ClientId, Audience, null, PS256, new DateTimeOffset(loaded.NotBefore).AddSeconds(-1)));
    }

    [Fact]
    public void SigningRejectsInvalidIdentifiersAndMissingPrivateKeysWithoutEchoingInput()
    {
        using var source = Certificate();
        using var publicOnly = X509Certificate2.CreateFromPem(source.ExportCertificatePem());
        var now = DateTimeOffset.UtcNow;
        foreach (var kid in new[] { "", " ", "line\nbreak", "ambiguous/id", "bad\"id", new string('a', 129) })
        {
            var error = Assert.Throws<ArgumentException>(() =>
                OAuthCertificate.CreateAssertion(source, ClientId, Audience, kid, PS256, now));
            Assert.Null(error.InnerException);
            Assert.DoesNotContain(ClientId, error.ToString());
            Assert.DoesNotContain(Audience, error.ToString());
            if (!string.IsNullOrWhiteSpace(kid)) Assert.DoesNotContain(kid, error.ToString());
        }
        Assert.Throws<ArgumentException>(() => OAuthCertificate.CreateAssertion(source, " ", Audience, null, PS256, now));
        Assert.Throws<ArgumentException>(() => OAuthCertificate.CreateAssertion(source, ClientId, "\r", null, PS256, now));
        Assert.Throws<ArgumentException>(() => OAuthCertificate.CreateAssertion(publicOnly, ClientId, Audience, null, PS256, now));
    }

    [Fact]
    public void EcPrivateKeyCanBeUsedForMutualTlsButNotForAnRsaAssertion()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=synthetic-client", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        File.WriteAllBytes(PathToPfx, certificate.Export(X509ContentType.Pfx));
        using var loaded = LoadPfx(mutualTls: true);
        using var privateKey = loaded.GetECDsaPrivateKey();
        Assert.NotNull(privateKey);
        Assert.Throws<ArgumentException>(() =>
            OAuthCertificate.CreateAssertion(loaded, ClientId, Audience, null, PS256, DateTimeOffset.UtcNow));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyMutualTlsWritesAnImportedPrivateKeyToTheWindowsProfile(bool mutualTls)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var source = Certificate();
        File.WriteAllBytes(PathToPfx, source.Export(X509ContentType.Pfx));
        using var loaded = LoadPfx(mutualTls: mutualTls);
        using var key = loaded.GetRSAPrivateKey();
        Assert.Equal(!mutualTls, key is RSACng { Key.IsEphemeral: true });
    }

    [Fact]
    public void StoreSelectionIsExactCaseInsensitiveAndRequiresOneMatch()
    {
        // Work only with a synthetic collection. Never open or change a machine or user store.
        using var first = Certificate();
        using var second = Certificate();
        var certificates = new X509Certificate2Collection { first, second };
        using (var selected = OAuthCertificate.Select(certificates, second.Thumbprint.ToLowerInvariant()))
        {
            Assert.NotSame(second, selected);
            Assert.Equal(second.RawData, selected.RawData);
            Assert.True(selected.HasPrivateKey);
        }
        Assert.Throws<InvalidOperationException>(() => OAuthCertificate.Select(certificates, second.Thumbprint[..39]));
        certificates.Add(second);
        Assert.Throws<InvalidOperationException>(() => OAuthCertificate.Select(certificates, second.Thumbprint));
    }

    [Fact]
    public void AmbiguousAndInvalidSourcesFailBeforeStoreAccess()
    {
        using var password = Password("store-password");
        string thumbprint = new('1', 40);
        Rejected(null, null, null);
        Rejected(PathToPfx, null, thumbprint);
        Rejected(null, password, thumbprint);
        Rejected(null, null, thumbprint, (StoreLocation)99);
        Rejected(null, null, "not-a-thumbprint");
        Rejected(null, null, new string('z', 40));
        Rejected("relative.pfx", null, null);
        Rejected(@"\\invalid.example\share\file.pfx", null, null);
        if (!OperatingSystem.IsWindows()) Rejected(null, null, thumbprint);

        static void Rejected(string? path, SecureString? secret, string? hash, StoreLocation location = StoreLocation.CurrentUser) =>
            Assert.Throws<ArgumentException>(() => OAuthCertificate.Load(path, secret, hash, location, mutualTls: false));
    }

    [Fact]
    public void InvalidPfxAndWrongPasswordNeverExposeProviderDetails()
    {
        using var source = Certificate();
        using var password = Password("protected-password");
        using var wrong = Password("wrong-password");

        Check();
        File.WriteAllBytes(PathToPfx, []);
        Check();
        File.WriteAllBytes(PathToPfx, new byte[1_048_577]);
        Check();
        File.WriteAllBytes(PathToPfx, source.RawData);
        Check();
        using var publicOnly = X509Certificate2.CreateFromPem(source.ExportCertificatePem());
        File.WriteAllBytes(PathToPfx, publicOnly.Export(X509ContentType.Pfx));
        Check();
        File.WriteAllBytes(PathToPfx, source.Export(X509ContentType.Pfx, password));
        Check(wrong);

        void Check(SecureString? supplied = null)
        {
            var error = Assert.Throws<ArgumentException>(() => LoadPfx(supplied));
            Assert.Null(error.InnerException);
            Assert.DoesNotContain(_folder.Name, error.ToString());
            Assert.DoesNotContain("private-fixture.pfx", error.ToString());
            Assert.DoesNotContain("wrong-password", error.ToString());
            Assert.DoesNotContain("protected-password", error.ToString());
        }
    }

    [Theory]
    [InlineData(-2, -1, X509KeyUsageFlags.DigitalSignature)]
    [InlineData(1, 2, X509KeyUsageFlags.DigitalSignature)]
    [InlineData(-1, 1, X509KeyUsageFlags.KeyEncipherment)]
    public void RejectsExpiredFutureAndNonSigningCertificates(int from, int to, X509KeyUsageFlags usage)
    {
        using var source = Certificate(from, to, usage);
        File.WriteAllBytes(PathToPfx, source.Export(X509ContentType.Pfx));
        Assert.Throws<ArgumentException>(() => LoadPfx());
    }

    private X509Certificate2 LoadPfx(SecureString? password = null, bool mutualTls = false) =>
        OAuthCertificate.Load(PathToPfx, password, null, StoreLocation.CurrentUser, mutualTls);

    private static X509Certificate2 Certificate(int from = -1, int to = 1,
        X509KeyUsageFlags usage = X509KeyUsageFlags.DigitalSignature)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=synthetic-client", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(from), DateTimeOffset.UtcNow.AddDays(to));
    }

    private static SecureString Password(string value)
    {
        var result = new SecureString();
        foreach (char c in value) result.AppendChar(c);
        result.MakeReadOnly();
        return result;
    }

    private static JsonElement Decode(string part) => JsonSerializer.Deserialize<JsonElement>(Bytes(part));

    private static byte[] Bytes(string part) =>
        Convert.FromBase64String(part.Replace('-', '+').Replace('_', '/').PadRight((part.Length + 3) / 4 * 4, '='));
}
