using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using NuGet.Common;
using NuGet.Configuration;
using NuGet.Packaging.Signing;
using Super.Cli.Dependencies;
using Xunit;
using HashAlgorithmName = NuGet.Common.HashAlgorithmName;

namespace Super.Cli.Tests.Dependencies;

public sealed class SignatureTests : IDisposable
{
    private readonly AuditFixture _fixture = new();
    private readonly X509Certificate2 _author = Certificate(DateTimeOffset.UtcNow.AddYears(1));
    private readonly X509Certificate2 _repository = Certificate(DateTimeOffset.UtcNow.AddYears(1));

    public void Dispose()
    {
        _author.Dispose();
        _repository.Dispose();
        _fixture.Dispose();
    }

    private static X509Certificate2 Certificate(DateTimeOffset end)
    {
        using var key = RSA.Create(3072);
        var request = new CertificateRequest("CN=Super test signer", key, System.Security.Cryptography.HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.3")], critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        using var certificate = request.CreateSelfSigned(end.AddYears(-2), end);
        // Windows cannot sign with a key that only exists in memory.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
    }

    private Task<string> SignAsync(string file, bool author = true, X509Certificate2? certificate = null, params string[] owners) =>
        SignAsync(file, author, certificate, Audit.NuGetOrg, owners);

    // feed: The address that a repository signature names
    private async Task<string> SignAsync(string file, bool author, X509Certificate2? certificate, string feed, string[] owners)
    {
        string signed = file + ".signed";
        SignPackageRequest request = author
            ? new AuthorSignPackageRequest(new X509Certificate2(certificate ?? _author), HashAlgorithmName.SHA256)
            : new RepositorySignPackageRequest(new X509Certificate2(certificate ?? _repository), HashAlgorithmName.SHA256, HashAlgorithmName.SHA256,
                new Uri(feed), owners);
        using (request)
        using (var options = SigningOptions.CreateFromFilePaths(file, signed, overwrite: true, new X509SignatureProvider(null), NullLogger.Instance))
            await SigningUtility.SignAsync(options, request, default);
        File.Move(signed, file, overwrite: true);
        return file;
    }

    private static string Fingerprint(X509Certificate2 certificate) => certificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);

    private static string Trust(string certificate, bool untrustedRoot = true) => $"""
        <config><add key="signatureValidationMode" value="require" /></config>
        <trustedSigners><author name="company">
          <certificate fingerprint="{certificate}" hashAlgorithm="SHA256" allowUntrustedRoot="{(untrustedRoot ? "true" : "false")}" />
        </author></trustedSigners>
        """;

    private string Repository(string feed, string owners = "") => $"""
        <trustedSigners><repository name="mirror" serviceIndex="{feed}">
          <certificate fingerprint="{Fingerprint(_repository)}" hashAlgorithm="SHA256" allowUntrustedRoot="true" />{owners}
        </repository></trustedSigners>
        """;

    [Fact]
    public async Task RequiredSignaturesRejectAnUnsignedPackageAndAcceptATrustedSigner()
    {
        await SignAsync(_fixture.Package("Sample.Signed", "1.0.0"));
        _fixture.Package("Sample.Unsigned", "1.0.0");
        _fixture.AddProject(("Sample.Signed", "[1.0.0]"), ("Sample.Unsigned", "[1.0.0]"));
        // The mode comes from the configuration of NuGet, which would stop the restore itself.
        var (code, report, output) = await _fixture.AuditAsync(config: _fixture.Config(more: Trust(Fingerprint(_author))));
        Assert.Equal(1, code);
        Assert.Equal(["unsigned-package Sample.Unsigned"], AuditFixture.Rules(report));
        Assert.Contains("trusted signer", output);

        _fixture.AddProject(("Sample.Signed", "[1.0.0]"));
        Assert.Equal(0, (await _fixture.AuditAsync(config: _fixture.Config(more: Trust(Fingerprint(_author))))).Code);
        // The policy can require it too, and it can turn the check off.
        _fixture.AddProject(("Sample.Unsigned", "[1.0.0]"));
        Assert.Equal(1, (await _fixture.AuditAsync("""{"signatures":{"mode":"require"}}""")).Code);
        Assert.Equal(0, (await _fixture.AuditAsync("""{"signatures":{"mode":"accept"}}""", _fixture.Config(more: Trust(Fingerprint(_author))))).Code);
        (code, report, _) = await _fixture.AuditAsync("""{"signatures":{"mode":"off"}}""", _fixture.Config(more: Trust(Fingerprint(_author))));
        Assert.Equal(0, code);
        Assert.Equal("not checked", report.GetProperty("packages")[0].GetProperty("signature").GetString());
    }

    // The restore reads a copy of the configuration in another folder.
    [Theory]
    [InlineData(null)]
    [InlineData("feeds/private")]
    [InlineData("feeds")]
    [InlineData("absolute")]
    public async Task ARelativeFeedStillCountsFromItsConfiguration(string? variable)
    {
        string folder = Path.Combine(_fixture.Root, "feeds", "private");
        Directory.CreateDirectory(folder);
        File.Move(await SignAsync(_fixture.Package("Sample.Signed", "1.0.0")), Path.Combine(folder, "Sample.Signed.1.0.0.nupkg"));
        _fixture.AddProject(("Sample.Signed", "[1.0.0]"));
        string name = "SUPER_TEST_FEED_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(name, variable == "absolute" ? folder : variable);
        try
        {
            string value = variable switch { null => "feeds/private", "feeds" => $"%{name}%/private", _ => $"%{name}%" };
            string config = _fixture.Write("relative.config", $"""
                <configuration><packageSources><clear /><add key="private" value="{value}" /></packageSources>{Trust(Fingerprint(_author))}</configuration>
                """);
            var (code, report, output) = await _fixture.AuditAsync(Approve(folder), config);
            Assert.True(code == 0, output);
            Assert.Equal("Sample.Signed", Assert.Single(report.GetProperty("packages").EnumerateArray()).GetProperty("id").GetString());
            // The policy compares the full path, whatever the configuration says.
            (_, report, _) = await _fixture.AuditAsync(Approve(Path.Combine(_fixture.Root, "other")), config);
            Assert.Equal(["unapproved-feed Sample.Signed"], AuditFixture.Rules(report));
        }
        finally { Environment.SetEnvironmentVariable(name, null); }
    }

    private static string Approve(string feed) => JsonSerializer.Serialize(new { feeds = new { approved = new[] { feed } } });

    // NuGet records the address of a server as it is written, and so it does on Windows with a path that has a drive.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFeedCannotLeaveAnApprovedPlace(bool web)
    {
        _fixture.Package("Sample.Signed", "1.0.0");
        _fixture.AddProject(("Sample.Signed", "[1.0.0]"));
        using var server = new FeedServer(_fixture.Feed);
        string feed = web ? server.Index : _fixture.Feed;
        string approved = web ? new Uri(new Uri(server.Index), "/approved").AbsoluteUri : Directory.CreateDirectory(Path.Combine(_fixture.Root, "approved")).FullName;
        string config = _fixture.Write("around.config", $"""
            <configuration><packageSources><clear /><add key="private" value="{approved}/..{feed[approved.LastIndexOfAny(['/', '\\'])..]}" allowInsecureConnections="true" /></packageSources></configuration>
            """);
        var (_, report, output) = await _fixture.AuditAsync(Approve(approved + "/*"), config);
        Assert.Contains("unapproved-feed Sample.Signed", AuditFixture.Rules(report));
        (_, report, output) = await _fixture.AuditAsync(Approve(feed), config);
        Assert.DoesNotContain("unapproved-feed Sample.Signed", AuditFixture.Rules(report));
        Assert.Contains("Sample.Signed", output);
    }

    [Fact]
    public async Task AnotherSignerAnUntrustedRootAndAChangedArchiveAreNotTrusted()
    {
        string file = await SignAsync(_fixture.Package("Sample.Signed", "1.0.0"));
        _fixture.AddProject(("Sample.Signed", "[1.0.0]"));
        var (code, report, output) = await _fixture.AuditAsync(config: _fixture.Config(more: Trust(Fingerprint(_repository))));
        Assert.Equal(1, code);
        Assert.Equal(["untrusted-signer Sample.Signed"], AuditFixture.Rules(report));
        Assert.Contains(Fingerprint(_author).ToLowerInvariant(), output);
        // The fingerprint is right, but nobody vouches for a certificate that signed itself.
        (_, report, output) = await _fixture.AuditAsync(config: _fixture.Config(more: Trust(Fingerprint(_author), untrustedRoot: false)));
        Assert.Equal(["untrusted-signer Sample.Signed"], AuditFixture.Rules(report));
        Assert.Contains("does not trust the issuer", output);

        using (var archive = ZipFile.Open(file, ZipArchiveMode.Update))
        using (var writer = new StreamWriter(archive.CreateEntry("tools/added.txt").Open())) writer.Write("changed");
        var signature = await new SignatureCheck([]).CheckAsync(file, default);
        Assert.Equal(SignatureState.Invalid, signature.State);
        var scan = await _fixture.RunAsync("audit", "--feed", _fixture.Feed, "--configfile", _fixture.Config());
        Assert.Equal(1, scan.Code);
        Assert.Contains("critical  invalid-signature", scan.Output);
    }

    // NuGet warns with NU3040 and takes the strictest entry, whatever comes first and whom the entry is for.
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public async Task TheStrictestEntryOfACertificateCounts(bool first, bool second, bool trusted)
    {
        string author = await SignAsync(_fixture.Package("Sample.Signed", "1.0.0"));
        string repository = await SignAsync(_fixture.Package("Sample.Mirrored", "1.0.0"), author: false);
        CertificateItem Entry(X509Certificate2 certificate, bool untrustedRoot) => new(Fingerprint(certificate), HashAlgorithmName.SHA256, untrustedRoot);
        TrustedSignerItem[][] lists =
        [
            [new AuthorItem("a", Entry(_author, first)), new AuthorItem("b", Entry(_author, second))],
            [new AuthorItem("a", Entry(_author, first), Entry(_author, second))],
            [new AuthorItem("a", Entry(_author, first)), new RepositoryItem("b", "https://example.org/v3/index.json", Entry(_author, second))]
        ];
        foreach (var list in lists) Assert.Equal(trusted, (await new SignatureCheck(list).CheckAsync(author, default)).Trusted);
        var feeds = new[] { new RepositoryItem("a", Audit.NuGetOrg, Entry(_repository, first)), new("b", "https://example.org/v3/index.json", Entry(_repository, second)) };
        Assert.Equal(trusted, (await new SignatureCheck(feeds).CheckAsync(repository, default)).Trusted);
        // An entry for another feed alone does not cover the package.
        Assert.False((await new SignatureCheck(feeds[1..]).CheckAsync(repository, default)).Trusted);
    }

    // Linux verifies signatures during a restore by default, and macOS does with this variable.
    [Fact]
    public async Task AChangedPackageInAProjectIsAFindingEvenIfNuGetVerifies()
    {
        string file = await SignAsync(_fixture.Package("Sample.Signed", "1.0.0"));
        using (var archive = ZipFile.Open(file, ZipArchiveMode.Update))
        using (var writer = new StreamWriter(archive.CreateEntry("tools/added.txt").Open())) writer.Write("changed");
        _fixture.Package("System.Text.Json", "8.0.4");
        _fixture.AddProject(("Sample.Signed", "[1.0.0]"), ("System.Text.Json", "[8.0.4]"));
        var start = new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        string policy = _fixture.Write("policy.json", """{"advisories":{"osv":false,"nuget":[]}}""");
        foreach (string arg in (string[])[typeof(Program).Assembly.Location, "deps", "audit", _fixture.Project, "--configfile", _fixture.Config(), "--policy", policy])
            start.ArgumentList.Add(arg);
        start.Environment["DOTNET_NUGET_SIGNATURE_VERIFICATION"] = "true";
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        string error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        // Windows always verifies, so the restore stops there. The message still names the package.
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(2, process.ExitCode);
            Assert.Contains("NuGet refused Sample.Signed 1.0.0 because of its signature (NU3008)", error);
            return;
        }
        Assert.Equal((1, ""), (process.ExitCode, error));
        Assert.Contains("critical  invalid-signature", await output);
    }

    [Fact]
    public void TheMessageOfARefusedPackageRepeatsNoAddress()
    {
        // The text of NuGet 7 with the path and the address of a feed.
        const string line = "/work/key-sentinel/Inventory.csproj : error NU3008: Package 'xunit.abstractions 2.0.3' from source "
            + "'https://packages.example.com/key-sentinel/': The package integrity check failed.";
        string message = Sbom.NuGetRestore.SignatureProblem(line)!;
        Assert.StartsWith("NuGet refused xunit.abstractions 2.0.3 because of its signature (NU3008).", message);
        Assert.DoesNotContain("sentinel", message);
        Assert.Null(Sbom.NuGetRestore.SignatureProblem(line.Replace("NU3008", "NU1101")));
        Assert.Null(Sbom.NuGetRestore.SignatureProblem("error NU3008: Package '\u001b[2J 1.0.0'"));
    }

    [Theory]
    [InlineData("accept")]
    [InlineData("off")]
    public async Task AMirroredPackageIsPublicIfItsFeedConfirmsTheCertificate(string mode)
    {
        // Nobody trusts this certificate, like an old one of nuget.org on macOS.
        await SignAsync(_fixture.Package("Sample.Mirrored", "1.0.0"), author: false);
        Answer(Audit.NuGetOrg, Fingerprint(_repository));
        var report = await ConfusionAsync(mode, Audit.NuGetOrg);
        Assert.Empty(report.Findings);
        Assert.DoesNotContain(report.Gaps, gap => gap.Blocks);

        // nuget.org answers and does not know the certificate, so the signature is somebody else's.
        // That is also true if this computer trusts the certificate.
        Answer(Audit.NuGetOrg, "00");
        foreach (string trust in new[] { "", Repository(Audit.NuGetOrg) })
        {
            report = await ConfusionAsync(mode, Audit.NuGetOrg, trust);
            Assert.Equal(["dependency-confusion"], report.Findings.Select(finding => finding.Rule));
            if (mode == "accept") Assert.Equal(trust.Length > 0, Assert.Single(report.Packages).Signature!.Trusted);
        }

        // If nuget.org is not one of the feeds that answer, the audit does not guess. Another feed cannot confirm its signature,
        // even if both use the certificate.
        string everyone = Directory.CreateDirectory(Path.Combine(_fixture.Root, "Public feed")).FullName;
        AuditFixture.PackageIn(everyone, "Sample.Mirrored", "2.0.0");
        _fixture.AddProject(("Sample.Mirrored", "[1.0.0]"));
        foreach (string? certificate in new[] { null, Fingerprint(_repository) })
        {
            using var open = new FeedServer(everyone) { Certificate = certificate };
            string config = _fixture.Config($"<add key='everyone' value='{open.Index}' allowInsecureConnections='true' />");
            var (code, mirror, _) = await _fixture.AuditAsync($$$"""{"signatures":{"mode":"{{{mode}}}"},"confusion":{"publicFeeds":["{{{open.Index}}}"]}}""", config);
            Assert.Equal(3, code);
            Assert.Empty(AuditFixture.Rules(mirror));
            Assert.Equal(["confusion Sample.Mirrored 1.0.0"], AuditFixture.Blocking(mirror));
        }
    }

    [Theory]
    [InlineData("accept")]
    [InlineData("off")]
    public async Task ACertificateThatTwoFeedsShareDoesNotMakeAPrivatePackagePublic(string mode)
    {
        const string everyone = "https://packages.example.com/public/index.json";
        await SignAsync(_fixture.Package("Sample.Mirrored", "1.0.0"), author: false, null, "https://packages.example.com/private/index.json", []);
        Answer(everyone, Fingerprint(_repository));
        Assert.Equal(["dependency-confusion"], (await ConfusionAsync(mode, everyone)).Findings.Select(finding => finding.Rule));

        await SignAsync(_fixture.Package("Sample.Copy", "1.0.0"), author: false, null, everyone, []);
        Assert.Empty((await ConfusionAsync(mode, everyone, ids: ["Sample.Copy"])).Findings);
    }

    [Fact]
    public async Task AnUnreadableListOfCertificatesCostsNoFindingOfAnotherPackage()
    {
        await SignAsync(_fixture.Package("Sample.Mirrored", "1.0.0"), author: false);
        _fixture.Package("Sample.Copy", "1.0.0");
        Answer(Audit.NuGetOrg, Fingerprint(_repository));
        _fixture.Services.Reply("https://api.nuget.org/v3/test/signatures", HttpStatusCode.BadRequest);
        var report = await ConfusionAsync("accept", Audit.NuGetOrg, ids: ["Sample.Mirrored", "Sample.Copy"]);
        Assert.Equal(["dependency-confusion Sample.Copy"], report.Findings.Select(finding => $"{finding.Rule} {finding.Package.Id}"));
        Assert.Equal(["Sample.Mirrored 1.0.0"], report.Gaps.Where(gap => gap.Check == "confusion").Select(gap => gap.Subject));
    }

    /// <summary>A public feed that has version 3.0.0 of the packages and says which certificate it signs with.</summary>
    private void Answer(string index, string certificate)
    {
        string root = index[..(index.LastIndexOf('/') + 1)] + "test/";
        _fixture.Services.Reply(index, $$"""
            {"resources":[{"@id":"{{root}}flat/","@type":"PackageBaseAddress/3.0.0"},{"@id":"{{root}}signatures","@type":"RepositorySignatures/4.7.0"},
            {"@id":"https://api.nuget.org/v3/vulnerabilities/index.json","@type":"VulnerabilityInfo/6.7.0"}]}
            """);
        _fixture.Services.Reply(root + "signatures", $$$"""{"signingCertificates":[{"fingerprints":{"2.16.840.1.101.3.4.2.1":"{{{certificate}}}"}}]}""");
        foreach (string id in new[] { "sample.mirrored", "sample.copy" })
            _fixture.Services.Reply($"{root}flat/{id}/index.json", """{"versions":["3.0.0"]}""");
    }

    /// <summary>Audits packages that came from the private feed without a restore, because NuGet cannot reach the recorded feeds.</summary>
    private async Task<AuditReport> ConfusionAsync(string mode, string everyone, string trust = "", params string[] ids)
    {
        var set = new PackageSet(_fixture.Root, null!, null!);
        foreach (string id in ids.DefaultIfEmpty("Sample.Mirrored")) set.Packages.Add(new(new(id, "1.0.0", null, "signed", "MIT", null, [], []) { ArchiveFile = Path.Combine(_fixture.Feed, id + ".1.0.0.nupkg") })
            { Feed = _fixture.Feed });
        using var client = new HttpClient(_fixture.Services, disposeHandler: false);
        return await new Audit(Policy.Parse($$$"""{"signatures":{"mode":"{{{mode}}}"},"confusion":{"publicFeeds":["{{{everyone}}}"]}}"""),
            new NuGetConfiguration(_fixture.Config($"<add key='everyone' value='{everyone}'/>", trust), _fixture.Root), new WebReader(client), null, AuditFixture.Now)
            .RunAsync("test", true, set, default);
    }

    [Fact]
    public async Task ACopyWithAnotherSignatureHasTheSameContent()
    {
        string everyone = Directory.CreateDirectory(Path.Combine(_fixture.Root, "Public feed")).FullName;
        string file = _fixture.Package("Sample.Copy", "1.0.0");
        string other = Path.Combine(everyone, Path.GetFileName(file));
        File.Copy(file, other);
        await SignAsync(file);
        _fixture.AddProject(("Sample.Copy", "[1.0.0]"));
        using var open = new FeedServer(everyone);
        string config = _fixture.Config(more: "<packageSourceMapping><packageSource key='private'><package pattern='*'/></packageSource></packageSourceMapping>",
            sources: $"<add key='everyone' value='{open.Index}' allowInsecureConnections='true' />");
        string policy = $$$"""{"confusion":{"publicFeeds":["{{{open.Index}}}"]}}""";
        var (code, report, _) = await _fixture.AuditAsync(policy, config);
        Assert.Equal((0, 0), (code, AuditFixture.Rules(report).Length));
        File.Delete(other);
        AuditFixture.PackageIn(everyone, "Sample.Copy", "1.0.0", license: "");
        Assert.Equal(["dependency-confusion Sample.Copy"], AuditFixture.Rules((await _fixture.AuditAsync(policy, config)).Report));
    }

    [Fact]
    public async Task ChecksOwnersAndExpiryOfARepositorySignature()
    {
        string file = await SignAsync(_fixture.Package("Sample.Repository", "1.0.0"), author: false, owners: ["contoso"]);
        async Task<PackageSignature> Check(string owners, string feed = Audit.NuGetOrg) => await new SignatureCheck(
            new NuGetConfiguration(_fixture.Config(more: Repository(feed, owners)), _fixture.Root).TrustedSigners).CheckAsync(file, default);
        Assert.True((await Check("")).Trusted);
        Assert.True((await Check("<owners>fabrikam;contoso</owners>")).Trusted);
        Assert.False((await Check("<owners>fabrikam</owners>")).Trusted);
        // The same certificate can sign for another feed, and the entry names only one.
        Assert.False((await Check("", "https://packages.example.com/v3/index.json")).Trusted);
        // An entry for an author does not cover a repository signature.
        Assert.False((await new SignatureCheck(new NuGetConfiguration(_fixture.Config(more: Trust(Fingerprint(_repository))), _fixture.Root).TrustedSigners)
            .CheckAsync(file, default)).Trusted);

        using var expired = Certificate(DateTimeOffset.UtcNow.AddSeconds(3));
        file = await SignAsync(_fixture.Package("Sample.Expired", "1.0.0"), certificate: expired);
        var signers = new NuGetConfiguration(_fixture.Config(more: Trust(Fingerprint(expired))), _fixture.Root).TrustedSigners;
        await Task.Delay(TimeSpan.FromSeconds(4));
        var signature = await new SignatureCheck(signers).CheckAsync(file, default);
        Assert.False(signature.Trusted);
        Assert.Contains("expired", signature.Signers[0].Problem);
    }

    [Fact]
    public async Task ReadsADamagedArchiveAsInvalidAndHonorsCancellation()
    {
        string file = Path.Combine(_fixture.Feed, "damaged.nupkg");
        File.WriteAllText(file, "no archive");
        Assert.Equal(SignatureState.Invalid, (await new SignatureCheck([]).CheckAsync(file, default)).State);
        file = _fixture.Package("Sample.Fake", "1.0.0", files: [(".signature.p7s", new byte[100])]);
        Assert.Equal(SignatureState.Invalid, (await new SignatureCheck([]).CheckAsync(file, default)).State);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SignatureCheck([]).CheckAsync(file, new CancellationToken(true)));
    }
}
