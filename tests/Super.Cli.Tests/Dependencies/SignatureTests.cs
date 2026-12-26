using System.Formats.Asn1;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using NuGet.Common;
using NuGet.Configuration;
using NuGet.Packaging.Signing;
using Super.Cli.Dependencies;
using Xunit;
using HashAlgorithmName = NuGet.Common.HashAlgorithmName;
using TimestampInfo = System.Security.Cryptography.Pkcs.Rfc3161TimestampTokenInfo;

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
    private async Task<string> SignAsync(string file, bool author, X509Certificate2? certificate, string feed, string[] owners, ITimestampProvider? time = null)
    {
        string signed = file + ".signed";
        SignPackageRequest request = author
            ? new AuthorSignPackageRequest(new X509Certificate2(certificate ?? _author), HashAlgorithmName.SHA256)
            : new RepositorySignPackageRequest(new X509Certificate2(certificate ?? _repository), HashAlgorithmName.SHA256, HashAlgorithmName.SHA256,
                new Uri(feed), owners);
        using (request)
        using (var options = SigningOptions.CreateFromFilePaths(file, signed, overwrite: true, new X509SignatureProvider(time), NullLogger.Instance))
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

    // Runs the real tool with its own user settings. The parent of the workspace is the temporary folder, which other users can share.
    [Theory]
    [InlineData(null)]
    [InlineData("not xml")]
    [InlineData("""
        <configuration>
          <config><add key="signatureValidationMode" value="accept" /></config>
          <packageSources><clear /></packageSources>
          <trustedSigners><clear /></trustedSigners>
        </configuration>
        """)]
    public async Task OnlyTheSettingsOfTheUserDecideWithoutAConfigFile(string? above)
    {
        await SignAsync(_fixture.Package("Sample.Signed", "1.0.0"));
        _fixture.Package("Sample.Unsigned", "1.0.0");
        _fixture.AddProject(("Sample.Signed", "[1.0.0]"), ("Sample.Unsigned", "[1.0.0]"));
        string home = Path.Combine(_fixture.Root, "home"), temp = Directory.CreateDirectory(Path.Combine(_fixture.Root, "temp")).FullName;
        string settings = Directory.CreateDirectory(Path.Combine(home, OperatingSystem.IsWindows() ? "NuGet" : ".nuget/NuGet")).FullName;
        File.Move(_fixture.Config(more: Trust(Fingerprint(_author))), Path.Combine(settings, "NuGet.Config"));
        if (above != null) File.WriteAllText(Path.Combine(temp, "nuget.config"), above);
        string policy = _fixture.Write("policy.json", """{"advisories":{"osv":false,"nuget":[]}}""");
        var start = new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string arg in (string[])[typeof(Program).Assembly.Location, "deps", "audit", _fixture.Project, "--policy", policy])
            start.ArgumentList.Add(arg);
        start.Environment.Remove("DOTNET_CLI_HOME");
        // A process that stays alive would keep the temporary folder open.
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment[OperatingSystem.IsWindows() ? "APPDATA" : "HOME"] = home;
        foreach (string name in new[] { "TMPDIR", "TEMP", "TMP" }) start.Environment[name] = temp;
        string used = Path.Combine(_fixture.Root, "used.config");
        if (!OperatingSystem.IsWindows())
        {
            // Only Windows refuses the unsigned package. For the others, keep the configuration that the restore gets as its last argument.
            string folder = Directory.CreateDirectory(Path.Combine(_fixture.Root, "bin")).FullName, script = Path.Combine(folder, "dotnet");
            File.WriteAllText(script, "#!/bin/sh\nfor last; do :; done\n/bin/cp \"$last\" \"$USED_CONFIG\"\nexec \"$REAL_DOTNET\" \"$@\"\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            start.Environment["REAL_DOTNET"] = ProgramPath.Find("dotnet");
            start.Environment["USED_CONFIG"] = used;
            start.Environment["PATH"] = folder;
        }
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        string error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal((1, ""), (process.ExitCode, error));
        Assert.Contains("unsigned-package", await output);
        Assert.Empty(Directory.EnumerateDirectories(temp, "super-deps-*"));
        if (OperatingSystem.IsWindows()) return;
        string config = File.ReadAllText(used);
        Assert.Contains("""<add key="signatureValidationMode" value="accept" />""", config);
        Assert.DoesNotContain("require", config);
        Assert.DoesNotContain("trustedSigners", config);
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
            new NuGetConfiguration(_fixture.Config($"<add key='everyone' value='{everyone}'/>", trust)), new WebReader(client), null, AuditFixture.Now)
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
            new NuGetConfiguration(_fixture.Config(more: Repository(feed, owners))).TrustedSigners).CheckAsync(file, default);
        Assert.True((await Check("")).Trusted);
        Assert.True((await Check("<owners>fabrikam;contoso</owners>")).Trusted);
        Assert.False((await Check("<owners>fabrikam</owners>")).Trusted);
        // The same certificate can sign for another feed, and the entry names only one.
        Assert.False((await Check("", "https://packages.example.com/v3/index.json")).Trusted);
        // On one server, only the case of the path can tell two feeds apart.
        Assert.False((await Check("", "https://api.nuget.org/V3/index.json")).Trusted);
        Assert.True((await Check("", "HTTPS://API.NuGet.org/v3/index.json")).Trusted);
        // An entry for an author does not cover a repository signature.
        Assert.False((await new SignatureCheck(new NuGetConfiguration(_fixture.Config(more: Trust(Fingerprint(_repository)))).TrustedSigners)
            .CheckAsync(file, default)).Trusted);

        var signature = await new SignatureCheck(new NuGetConfiguration(_fixture.Config(more: Repository(Audit.NuGetOrg))).TrustedSigners,
            DateTimeOffset.UtcNow.AddYears(2)).CheckAsync(file, default);
        Assert.False(signature.Trusted);
        Assert.Contains("expired", signature.Signers[0].Problem);
    }

    // The certificate of the author ends in one year, and the check runs a year later. Only a timestamp can show that the
    // signature is older than that.
    [Fact]
    public async Task OnlyATrustedTimestampOfTheSignatureItselfKeepsAnExpiredCertificateValid()
    {
        var now = DateTimeOffset.UtcNow;
        using var authority = new TimestampAuthority();
        using var stranger = new TimestampAuthority();
        using var web = new TimestampAuthority(purpose: "1.3.6.1.5.5.7.3.1");
        var roots = new X509Certificate2Collection { authority.Root, web.Root };
        int packages = 0;
        Assert.True(await Trusted(signature => authority.Confirm(signature, now)));
        // Nobody trusts this authority, and the certificate of the other one is for web servers.
        Assert.False(await Trusted(signature => stranger.Confirm(signature, now)));
        Assert.False(await Trusted(signature => web.Confirm(signature, now)));
        // The certificate had already ended, or the one of the authority did not exist yet.
        Assert.False(await Trusted(signature => authority.Confirm(signature, now.AddMonths(18))));
        Assert.False(await Trusted(signature => authority.Confirm(signature, now.AddYears(-3))));
        // A timestamp of something else, and one that is not a timestamp.
        Assert.False(await Trusted(_ => authority.Confirm([1, 2, 3], now)));
        Assert.False(await Trusted(_ => [0x30, 0]));

        async Task<bool> Trusted(Func<byte[], byte[]> confirm)
        {
            string file = await SignAsync(_fixture.Package("Sample.Old", $"1.0.{++packages}"), true, null, "", [], new Timestamps(confirm));
            var signers = new[] { new AuthorItem("company", new CertificateItem(Fingerprint(_author), HashAlgorithmName.SHA256, allowUntrustedRoot: true)) };
            // The certificate is still valid today, whoever confirms the time.
            Assert.True((await new SignatureCheck(signers, now, new()).CheckAsync(file, default)).Trusted);
            var signature = await new SignatureCheck(signers, now.AddYears(2), roots).CheckAsync(file, default);
            Assert.Equal(SignatureState.Signed, signature.State);
            Assert.Equal(!signature.Trusted, Assert.Single(signature.Signers).Problem?.Contains("no trusted timestamp") == true);
            return signature.Trusted;
        }
    }

    /// <summary>Adds an answer to the signature of a package, as the time server of an author does.</summary>
    private sealed class Timestamps(Func<byte[], byte[]> confirm) : ITimestampProvider
    {
        public Task<PrimarySignature> TimestampSignatureAsync(PrimarySignature signature, TimestampRequest request, ILogger logger, CancellationToken token)
        {
            var message = new SignedCms();
            message.Decode(signature.GetBytes());
            message.SignerInfos[0].AddUnsignedAttribute(new(new Oid("1.2.840.113549.1.9.16.2.14"), confirm(message.SignerInfos[0].GetSignature())));
            return Task.FromResult(PrimarySignature.Load(message.Encode()));
        }
    }

    private sealed class TimestampAuthority : IDisposable
    {
        private readonly X509Certificate2 _signer;
        internal X509Certificate2 Root { get; }

        internal TimestampAuthority(string purpose = "1.3.6.1.5.5.7.3.8")
        {
            var (start, end) = (DateTimeOffset.UtcNow.AddYears(-1), DateTimeOffset.UtcNow.AddYears(5));
            using var rootKey = RSA.Create(3072);
            var request = new CertificateRequest("CN=Super test root", rootKey, System.Security.Cryptography.HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, critical: true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, critical: true));
            using var root = request.CreateSelfSigned(start, end);
            Root = X509CertificateLoader.LoadCertificate(root.RawData);
            using var key = RSA.Create(3072);
            request = new("CN=Super test clock", key, System.Security.Cryptography.HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(purpose)], critical: true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
            using var issued = request.Create(root, start, end, [1, 2, 3, 4]);
            using var signer = issued.CopyWithPrivateKey(key);
            _signer = X509CertificateLoader.LoadPkcs12(signer.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
        }

        /// <summary>A timestamp token of RFC 3161 for this data.</summary>
        internal byte[] Confirm(byte[] data, DateTimeOffset time)
        {
            var info = new TimestampInfo(new Oid("1.2.3.4"), new Oid("2.16.840.1.101.3.4.2.1"), SHA256.HashData(data), new byte[] { 1 }, time);
            var message = new SignedCms(new ContentInfo(new Oid("1.2.840.113549.1.9.16.1.4"), info.Encode()));
            var signer = new CmsSigner(_signer) { DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"), IncludeOption = X509IncludeOption.EndCertOnly };
            // The token names its certificate, so that nobody can put another one in its place.
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence()) using (writer.PushSequence()) using (writer.PushSequence()) writer.WriteOctetString(SHA256.HashData(_signer.RawData));
            signer.SignedAttributes.Add(new AsnEncodedData(new Oid("1.2.840.113549.1.9.16.2.47"), writer.Encode()));
            message.ComputeSignature(signer);
            return message.Encode();
        }

        public void Dispose()
        {
            _signer.Dispose();
            Root.Dispose();
        }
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
