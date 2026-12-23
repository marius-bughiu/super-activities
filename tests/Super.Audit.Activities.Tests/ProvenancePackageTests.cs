using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Xunit;

namespace Super.Audit.Activities.Tests;

public sealed class ProvenancePackageTests : IDisposable
{
    private readonly DirectoryInfo _cache = Directory.CreateTempSubdirectory("Private Robot cache ");
    private const string Id = "Orders.Example";
    private const string Version = "1.2.3";
    private const string Project = """{"name":"Orders.Example","projectVersion":"1.2.3"}""";
    private string Root => Path.Combine(_cache.FullName, "orders.example", Version);
    private string Package => Path.Combine(Root, "orders.example.1.2.3.nupkg");

    [Theory]
    [InlineData("", "project.json")]
    [InlineData("content", "content/project.json")]
    [InlineData("lib/net8.0", "content/project.json")]
    [InlineData("lib/net45", @"lib\net45\project.json")]
    public void UsesTheJobDirectoryAndHashesTheWholeArchive(string relative, string manifest)
    {
        var job = Directory.CreateDirectory(Path.Combine(Root, relative));
        Create(Package, manifest: manifest, extra: zip => Add(zip, "content/.signature.p7s", "unrelated"u8));
        var result = ProvenancePackage.Read(job.FullName, Version + ".0+build", "opaque-job-key");
        var expected = new ProvenancePackage(Id, Version, Digest(File.ReadAllBytes(Package)), "unsigned", null);
        Assert.Equal(expected, result);
        Assert.Equal(expected, ProvenancePackage.Read(job.FullName, null));
    }

    [Fact]
    public void ACustomLocationRequiresAnExactPackageHintAndMatchingExtractedProject()
    {
        var job = _cache.CreateSubdirectory("custom/content");
        string manifest = Path.Combine(job.FullName, "project.json");
        var archive = Path.Combine(job.Parent!.FullName, "orders.example.1.2.3-beta.nupkg");
        Create(archive, version: "1.2.3-Beta+meta");
        File.WriteAllText(manifest, Project);

        var result = ProvenancePackage.Read(job.FullName, "1.2.3.0-beta", Id);
        Assert.Equal(new ProvenancePackage(Id, "1.2.3-Beta", Digest(File.ReadAllBytes(archive)), "unsigned", null), result);
        Assert.Equal("unavailable", ProvenancePackage.Read(job.FullName, "1.2.3-beta").Signature);
        Assert.Equal("unavailable", ProvenancePackage.Read(job.FullName, null, Id).Signature);
        File.WriteAllText(manifest, "another project");
        Assert.Equal("invalid", ProvenancePackage.Read(job.FullName, "1.2.3-beta", Id).Signature);
    }

    [Fact]
    public void ReportsPrimarySignerCertificateWithoutClaimingTrust()
    {
        using var key = RSA.Create(2048);
        using var primary = Certificate("primary", key);
        using var otherKey = RSA.Create(2048);
        using var unrelated = Certificate("unrelated", otherKey);
        var signer = new CmsSigner(primary) { IncludeOption = X509IncludeOption.EndCertOnly };
        signer.Certificates.Add(unrelated);
        var cms = new SignedCms(new ContentInfo("synthetic package signature"u8.ToArray()));
        cms.ComputeSignature(signer, silent: true);
        Create(Package, extra: zip => Add(zip, ".signature.p7s", cms.Encode()));

        var result = ProvenancePackage.Read(Root, Version);
        Assert.Equal(new ProvenancePackage(Id, Version, Digest(File.ReadAllBytes(Package)),
            "signed-unverified", Digest(primary.RawData)), result);

        static X509Certificate2 Certificate(string name, RSA key)
        {
            var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        }
    }

    [Theory]
    [InlineData(".signature.p7s", 1, 16)]
    [InlineData(".SIGNATURE.P7S", 1, 16)]
    [InlineData(".signature.p7s", 2, 16)]
    [InlineData(".signature.p7s", 1, 1024 * 1024 + 1)]
    public void AnUnreadableSignatureDoesNotEraseThePackageHashOrCountAsUnsigned(string name, int count, int size)
    {
        Create(Package, extra: zip =>
        {
            for (int i = 0; i < count; i++) Add(zip, name, new byte[size]);
        });
        Assert.Equal(new ProvenancePackage(Id, Version, Digest(File.ReadAllBytes(Package)), "invalid", null),
            ProvenancePackage.Read(Root, Version));
    }

    [Fact]
    public void NoArchiveOrMissingHostAnchorCannotEstablishAnUnsignedPackage()
    {
        var content = Directory.CreateDirectory(Path.Combine(Root, "content"));
        File.WriteAllText(Path.Combine(Root, ".signature.p7s"), "extracted only");
        // Even a matching archive elsewhere in the cache cannot establish the running bytes.
        Create(Path.Combine(_cache.FullName, "orders.example.1.2.3.nupkg"));
        var unknown = new ProvenancePackage(null, null, null, "unavailable", null);
        foreach (string? path in new[] { null, "relative", content.FullName })
            Assert.Equal(unknown, ProvenancePackage.Read(path, Version, Id));

        var custom = _cache.CreateSubdirectory("custom");
        File.WriteAllText(Path.Combine(custom.FullName, "project.json"), Project);
        Assert.Equal(unknown, ProvenancePackage.Read(custom.FullName, Version, "../orders.example"));
        Assert.Equal(unknown, ProvenancePackage.Read(custom.FullName, "../../1.2.3", Id));
    }

    [Theory]
    [InlineData("Another.Id", Version, Version, "content/project.json")]
    [InlineData(Id, "1.2.4", Version, "content/project.json")]
    [InlineData(Id, Version, "1.2.4", "content/project.json")]
    [InlineData(Id, Version, Version, "lib/dependency/project.json")]
    [InlineData(Id, "../private", Version, "content/project.json")]
    public void RejectsMismatchedOrMalformedIdentity(string id, string version, string deployed, string manifest)
    {
        Create(Package, id, version, manifest);
        Assert.Equal(new ProvenancePackage(null, null, null, "invalid", null), ProvenancePackage.Read(Root, deployed));
    }

    [Fact]
    public void ACorruptArchiveCannotExposePathsOrParserDetails()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Package, "private package diagnostic");
        Assert.Equal(new ProvenancePackage(null, null, null, "invalid", null), ProvenancePackage.Read(Root, Version));
    }

    private static void Create(string file, string id = Id, string version = Version,
        string manifest = "content/project.json", Action<ZipArchive>? extra = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        Add(zip, "Orders.Example.nuspec", Encoding.UTF8.GetBytes(
            $"<package xmlns='urn:test'><metadata><id>{id}</id><version>{version}</version></metadata></package>"));
        Add(zip, manifest, Encoding.UTF8.GetBytes(Project));
        extra?.Invoke(zip);
    }

    private static void Add(ZipArchive zip, string path, ReadOnlySpan<byte> content)
    {
        using var stream = zip.CreateEntry(path).Open();
        stream.Write(content);
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public void Dispose() => _cache.Delete(recursive: true);
}
