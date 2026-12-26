using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Super.Cli.Dependencies;
using Xunit;

namespace Super.Cli.Tests.Dependencies;

public sealed class FeedTests : IDisposable
{
    private const string Password = "feed-secret-sentinel";
    private const string Address = "https://packages.example.com/v3/index.json";
    private readonly AuditFixture _fixture = new();
    public void Dispose() => _fixture.Dispose();

    private static string Credentials(string source) => $"""
        <packageSourceCredentials><{source}><add key="Username" value="reader"/><add key="ClearTextPassword" value="{Password}"/></{source}></packageSourceCredentials>
        """;

    [Fact]
    public async Task APrivatePackageWhoseIdIsAlsoPublicIsADependencyConfusionRisk()
    {
        string everyone = Directory.CreateDirectory(Path.Combine(_fixture.Root, "Public feed")).FullName;
        AuditFixture.PackageIn(everyone, "Contoso.Shared", "99.0.0");
        AuditFixture.PackageIn(everyone, "Sample.Public", "1.0.0");
        // A file that only processes have does not hide the private library.
        _fixture.Package("Contoso.Shared", "1.0.0", files: ("content/project.json", "{}"u8.ToArray()));
        _fixture.Package("Contoso.Internal", "1.0.0");
        using var closed = new FeedServer(_fixture.Feed, "reader", Password);
        using var open = new FeedServer(everyone);
        _fixture.AddProject(("Contoso.Shared", "[1.0.0]"), ("Contoso.Internal", "[1.0.0]"), ("Sample.Public", "[1.0.0]"));
        string config = _fixture.Write("feeds.config", $"""
            <configuration>
              <packageSources><clear />
                <add key="company" value="{closed.Index}" allowInsecureConnections="true" />
                <add key="everyone" value="{open.Index}" allowInsecureConnections="true" />
              </packageSources>
              {Credentials("company")}
            </configuration>
            """);
        var (code, report, output) = await _fixture.AuditAsync($$$"""{"confusion":{"publicFeeds":["{{{open.Index}}}"]}}""", config);
        Assert.Equal(1, code);
        Assert.Equal(["dependency-confusion Contoso.Shared"], AuditFixture.Rules(report));
        Assert.Contains("came from company (localhost), but everyone also has this ID", output);
        Assert.DoesNotContain(Password, output + report);
        Assert.DoesNotContain(closed.Index, output + report);
        // The public feed learns the two IDs but never the credential.
        Assert.Contains(_fixture.Services.Requests, request => request.Address.AbsoluteUri.EndsWith("contoso.shared/index.json", StringComparison.Ordinal));
        Assert.All(_fixture.Services.Requests, request => Assert.Null(request.Authorization));

        // Mapping is mentioned, but it does not remove the finding.
        string mapped = File.ReadAllText(config).Replace("</configuration>", """
            <packageSourceMapping><packageSource key="company"><package pattern="Contoso.*"/></packageSource>
            <packageSource key="everyone"><package pattern="*"/></packageSource></packageSourceMapping></configuration>
            """);
        (code, _, output) = await _fixture.AuditAsync($$$"""{"confusion":{"publicFeeds":["{{{open.Index}}}"]}}""", _fixture.Write("mapped.config", mapped));
        Assert.Equal(1, code);
        Assert.Contains("Package source mapping keeps this ID away", output);
    }

    // The result must not depend on which file name comes first.
    [Theory]
    [InlineData("Aaa.Process", "Zzz.Process")]
    [InlineData("Zzz.Process", "Aaa.Process")]
    public async Task ALibraryInTheFeedIsStillADependencyOfTheProcessesThere(string pinned, string floating)
    {
        string everyone = Directory.CreateDirectory(Path.Combine(_fixture.Root, "Public feed")).FullName;
        AuditFixture.PackageIn(everyone, "Contoso.Shared", "99.0.0");
        _fixture.Package("Contoso.Shared", "1.0.0");
        _fixture.Process(pinned, ("Contoso.Shared", "[1.0.0]"));
        _fixture.Process(floating, ("Contoso.Shared", "1.*"));
        using var open = new FeedServer(everyone);
        string config = _fixture.Config($"<add key='everyone' value='{open.Index}' allowInsecureConnections='true' />");
        var (code, report) = await _fixture.ScanAsync(_fixture.Feed, config, $$$"""
            {"confusion":{"publicFeeds":["{{{open.Index}}}"]},"feeds":{"approved":["{{{open.Index}}}"]}}
            """);
        Assert.Equal(1, code);
        Assert.Equal(["dependency-confusion Contoso.Shared", "unapproved-feed Contoso.Shared", "floating-version Contoso.Shared"], AuditFixture.Rules(report));
        Assert.Equal(floating + ".1.0.0.nupkg", report.GetProperty("findings")[2].GetProperty("origin").GetString());
        Assert.Equal(3, report.GetProperty("packages").GetArrayLength());
        Assert.Equal(["1.*", "[1.0.0]"], report.GetProperty("packages").EnumerateArray().Single(package => package.GetProperty("id").GetString() == "Contoso.Shared")
            .GetProperty("requested").EnumerateArray().Select(range => range.GetString()).Order(StringComparer.Ordinal));
        Assert.Empty(AuditFixture.Blocking(report));
    }

    [Theory]
    [InlineData("accept")]
    [InlineData("off")]
    public async Task ACopyOfAPublicPackageIsNotPrivate(string signatures)
    {
        string everyone = Directory.CreateDirectory(Path.Combine(_fixture.Root, "Public feed")).FullName;
        foreach (string id in new[] { "Sample.Copy", "Sample.Changed", "Sample.Broken" }) _fixture.Package(id, "1.0.0");
        File.Copy(Path.Combine(_fixture.Feed, "Sample.Copy.1.0.0.nupkg"), Path.Combine(everyone, "Sample.Copy.1.0.0.nupkg"));
        AuditFixture.PackageIn(everyone, "Sample.Changed", "1.0.0", license: "");
        AuditFixture.PackageIn(everyone, "Sample.Broken", "1.0.0");
        _fixture.AddProject(("Sample.Copy", "[1.0.0]"), ("Sample.Changed", "[1.0.0]"), ("Sample.Broken", "[1.0.0]"));
        using var open = new FeedServer(everyone) { Broken = "Sample.Broken" };
        // A folder in publicFeeds is not asked, because it has no address.
        string config = _fixture.Config($"<add key='everyone' value='{open.Index}' allowInsecureConnections='true' /><add key='copies' value='{everyone}' />");
        // NuGet can take the packages from any of the feeds, so pin the private one.
        File.WriteAllText(config, File.ReadAllText(config).Replace("</configuration>", """
            <packageSourceMapping><packageSource key="private"><package pattern="*"/></packageSource></packageSourceMapping></configuration>
            """));
        var (code, report, output) = await _fixture.AuditAsync($$$"""
            {"signatures":{"mode":"{{{signatures}}}"},"confusion":{"publicFeeds":["{{{open.Index}}}",{{{JsonSerializer.Serialize(everyone)}}}]}}
            """, config);
        Assert.Equal(1, code);
        Assert.Equal(["dependency-confusion Sample.Changed"], AuditFixture.Rules(report));
        Assert.Equal(["confusion Sample.Broken 1.0.0"], AuditFixture.Blocking(report));
        Assert.Contains("cannot be compared with the one on everyone", output);

        // The user can name the folder with the copies as public.
        (code, report, _) = await _fixture.AuditAsync($$$"""
            {"confusion":{"publicFeeds":["{{{open.Index}}}",{{{JsonSerializer.Serialize(_fixture.Feed)}}}]}}
            """, config);
        Assert.Equal(0, code);
        Assert.Empty(AuditFixture.Rules(report));
    }

    [Fact]
    public async Task APackageOfAFallbackFolderKeepsTheFeedThatFilledIt()
    {
        string everyone = Directory.CreateDirectory(Path.Combine(_fixture.Root, "Public feed")).FullName;
        AuditFixture.PackageIn(everyone, "Contoso.Shared", "99.0.0");
        _fixture.Package("Contoso.Shared", "1.0.0");
        _fixture.AddProject(("Contoso.Shared", "[1.0.0]"));
        using var open = new FeedServer(everyone);
        string policy = $$$"""{"confusion":{"publicFeeds":["{{{open.Index}}}"]},"feeds":{"approved":["{{{open.Index}}}"]}}""";
        string sources = $"<add key='everyone' value='{open.Index}' allowInsecureConnections='true' />";
        // A restore fills the folder and records the feed of the package.
        string fallback = Path.Combine(_fixture.Root, "Fallback");
        Assert.Equal(0, await Sbom.SbomCommand.RunAsync(["sbom", _fixture.Project, "--configfile", _fixture.Config(), "--cache", fallback], TextWriter.Null, TextWriter.Null, default));
        string config = _fixture.Config(sources, $"<fallbackPackageFolders><add key='shared' value='{fallback}'/></fallbackPackageFolders>");
        var (code, report, _) = await _fixture.AuditAsync(policy, config);
        Assert.Empty(AuditFixture.Blocking(report));
        Assert.Equal((1, "dependency-confusion Contoso.Shared, unapproved-feed Contoso.Shared"), (code, string.Join(", ", AuditFixture.Rules(report))));
    }

    [Fact]
    public async Task AFreeIdOnNuGetOrgIsReportedUnlessThePrefixIsReserved()
    {
        string config = _fixture.Config($"<add key='nuget.org' value='{Audit.NuGetOrg}'/><add key='down' value='https://packages.example.com/public'/>");
        _fixture.Services.Reply("https://api.nuget.org/v3-flatcontainer/contoso.taken/index.json", """{"versions":["2.0.0"]}""");
        var set = Set(("Contoso.Taken", _fixture.Feed), ("Contoso.Free", _fixture.Feed), ("UiPath.Reserved", _fixture.Feed),
            ("Sample.Public", Audit.NuGetOrg), ("Sample.Unknown", null));
        var report = await RunAsync(set, config, """
            {"confusion":{"publicFeeds":["https://api.nuget.org/v3/index.json","https://packages.example.com/public"]}}
            """);
        Assert.Equal(["dependency-confusion Contoso.Taken High", "available-public-id Contoso.Free Low"],
            report.Findings.Where(finding => finding.Rule is not "unknown-license").Select(finding => $"{finding.Rule} {finding.Package.Id} {finding.Severity}"));
        // A feed that does not answer, and a package without a recorded source, are not checked.
        Assert.Equal(["down", "Sample.Unknown 1.0.0"], report.Gaps.Where(gap => gap.Check == "confusion").Select(gap => gap.Subject));
        Assert.DoesNotContain(_fixture.Services.Requests, request => request.Address.AbsoluteUri.Contains("sample.public", StringComparison.Ordinal));

        _fixture.Services.Requests.Clear();
        report = await RunAsync(set, config, """{"advisories":{"osv":false,"nuget":[]},"confusion":{"exists":"off","available":"off"}}""");
        Assert.Empty(_fixture.Services.Requests);
        Assert.Contains(report.Gaps, gap => gap is { Check: "advisories", Blocks: true });
    }

    private PackageSet Set(params (string Id, string? Feed)[] packages)
    {
        var set = new PackageSet(_fixture.Root, null!, null!);
        foreach (var (id, feed) in packages)
            set.Packages.Add(new(new(id, "1.0.0", null, "unsigned", "MIT", null, [], []) { ArchiveFile = _fixture.Package(id, "1.0.0") })
                { Feed = feed, Path = [id], Origin = "project.json" });
        return set;
    }

    [Fact]
    public async Task AFailedAnswerForOnePackageCostsNoFindingOfAnother()
    {
        // The audit asks for eight packages at a time. The first eight have one failure and one finding, the last ones another finding.
        string[] ids = ["Contoso.A", .. Enumerable.Range(1, 8).Select(number => $"Contoso.B{number}"), "Contoso.C"];
        foreach (string id in new[] { "contoso.a", "contoso.c" })
            _fixture.Services.Reply($"https://api.nuget.org/v3-flatcontainer/{id}/index.json", """{"versions":["2.0.0"]}""");
        _fixture.Services.Reply("https://api.nuget.org/v3-flatcontainer/contoso.b1/index.json", HttpStatusCode.BadRequest);
        string config = _fixture.Config($"<add key='nuget.org' value='{Audit.NuGetOrg}'/>");
        var report = await RunAsync(Set(ids.Select(id => (id, (string?)_fixture.Feed)).ToArray()), config, """{"confusion":{"available":"off"}}""");
        Assert.Equal(["Contoso.A", "Contoso.C"], report.Findings.Where(finding => finding.Rule == "dependency-confusion").Select(finding => finding.Package.Id));
        var gap = Assert.Single(report.Gaps, gap => gap.Check == "confusion");
        Assert.Equal(("Contoso.B1 1.0.0", true), (gap.Subject, gap.Blocks));
        Assert.StartsWith("nuget.org did not say whether it has this ID. ", gap.Reason);
    }

    private async Task<AuditReport> RunAsync(PackageSet set, string config, string policy)
    {
        using var client = new HttpClient(_fixture.Services, disposeHandler: false);
        return await new Audit(Policy.Parse(policy), new NuGetConfiguration(config), new WebReader(client), null, AuditFixture.Now)
            .RunAsync("test", true, set, default);
    }

    [Fact]
    public async Task ScansARemoteFeedWithItsCredentialAndReportsWhatItCannotDownload()
    {
        _fixture.Package("System.Text.Json", "8.0.4");
        _fixture.Package("Sample.Other", "1.0.0");
        using var server = new FeedServer(_fixture.Feed, "reader", Password);
        string config = _fixture.Write("remote.config", $"""
            <configuration><packageSources><clear /><add key="tenant" value="{server.Index}" allowInsecureConnections="true" /></packageSources>
            {Credentials("tenant")}</configuration>
            """);
        var (code, output, error) = await _fixture.RunAsync("audit", "--feed", "tenant", "--configfile", config);
        Assert.Equal((1, ""), (code, error));
        Assert.Contains("GHSA-8g4q-xg66-9fp4", output);
        Assert.Contains("2 packages", output);
        Assert.Equal(0, server.Denied);
        Assert.DoesNotContain(Password, output);
        Assert.All(_fixture.Services.Requests.Where(request => !request.Address.IsLoopback), request => Assert.Null(request.Authorization));

        (code, output, error) = await _fixture.RunAsync("audit", "--feed", "tenant", "--configfile",
            _fixture.Write("wrong.config", File.ReadAllText(config).Replace(Password, "wrong-sentinel")));
        Assert.Equal((2, "", "localhost answered HTTP 401."), (code, output, error.Trim()));
    }

    [Fact]
    public async Task AFeedThatDeliversAnotherPackageOrVersionLeavesAGap()
    {
        // The feed lists 8.0.4, which has a known vulnerability, and delivers 8.0.5.
        File.Move(_fixture.Package("System.Text.Json", "8.0.5"), Path.Combine(_fixture.Feed, "System.Text.Json.8.0.4.nupkg"));
        using (var archive = ZipFile.Open(_fixture.Package("Sample.Listed", "1.0.0"), ZipArchiveMode.Update))
        {
            var entry = archive.GetEntry("Sample.Listed.nuspec")!;
            string text;
            using (var reader = new StreamReader(entry.Open())) text = reader.ReadToEnd();
            entry.Delete();
            using var writer = new StreamWriter(archive.CreateEntry("Sample.Listed.nuspec").Open());
            writer.Write(text.Replace("<id>Sample.Listed</id>", "<id>Sample.Delivered</id>"));
        }
        _fixture.Package("Sample.Right", "1.0.0");
        using var server = new FeedServer(_fixture.Feed);
        var (code, report) = await _fixture.ScanAsync("tenant", _fixture.Config($"<add key='tenant' value='{server.Index}' allowInsecureConnections='true' />"));
        Assert.Equal(3, code);
        Assert.Equal(["package Sample.Listed 1.0.0", "package System.Text.Json 8.0.4"], AuditFixture.Blocking(report).Order(StringComparer.Ordinal));
        Assert.Equal(["Sample.Right"], report.GetProperty("packages").EnumerateArray().Select(package => package.GetProperty("id").GetString()));
    }

    [Theory]
    [InlineData(@"C:\Users\robot\Packages", @"C:\Users\robot\Packages\", true)]
    [InlineData(@"\\server\feeds\*", @"\\server\feeds\public", true)]
    [InlineData(@"C:\Packages\*", @"C:\Private\public", false)]
    [InlineData("https://packages.example.com/*", "https://packages.example.com/v3/index.json", true)]
    [InlineData("https://packages.example.com/v3/index.json/", "https://PACKAGES.example.com/v3/index.json", true)]
    [InlineData("https://packages.example.com", "https://packages.example.com.contoso.com", false)]
    // ".." leads out of the approved place.
    [InlineData(@"C:\Packages\*", @"C:\Packages\..\Private", false)]
    [InlineData(@"C:\Packages\*", @"C:\Private\..\Packages\public", true)]
    [InlineData("https://packages.example.com/team/*", "https://packages.example.com/team/../other/index.json", false)]
    [InlineData("https://packages.example.com/team/*", "https://packages.example.com/other/%2e%2e/team/index.json", true)]
    [InlineData("https://*.example.com/*", "https://packages.example.com:443/My Team/index.json", true)]
    [InlineData("*", "https://packages.example.com/index.json", true)]
    // The case of a path can lead to another feed. The one of a scheme, a host or a Windows folder cannot.
    [InlineData("https://packages.example.com/Team/index.json", "https://packages.example.com/team/index.json", false)]
    [InlineData("https://packages.example.com/team/*", "https://packages.example.com/Team/index.json", false)]
    [InlineData("https://packages.example.com/index.json?feed=Team", "https://packages.example.com/index.json?feed=team", false)]
    [InlineData("HTTPS://Packages.Example.com/Team/*", "https://PACKAGES.example.com/Team/index.json", true)]
    [InlineData("HTTPS://*.Example.com/Team/*", "https://packages.example.com/Team/index.json", true)]
    [InlineData("HTTPS://*.Example.com/team/*", "https://packages.example.com/Team/index.json", false)]
    [InlineData("*/Team/index.json", "https://packages.example.com/Team/index.json", true)]
    [InlineData("*/team/index.json", "https://packages.example.com/Team/index.json", false)]
    [InlineData(@"c:\packages\TEAM", @"C:\Packages\Team", true)]
    [InlineData("file:///C:/packages/*", @"C:\Packages\Team", true)]
    // A slash at the end of a path means nothing. In a query it can select another feed.
    [InlineData("https://packages.example.com/index.json?feed=team", "https://packages.example.com/index.json?feed=team/", false)]
    [InlineData("https://packages.example.com/index.json?feed=team/", "https://packages.example.com/index.json?feed=team", false)]
    [InlineData("https://packages.example.com/index.json?feed=team/", "https://packages.example.com/index.json?feed=team/", true)]
    [InlineData("https://packages.example.com/index.json/?feed=team", "https://packages.example.com/index.json?feed=team", true)]
    [InlineData("https://*.example.com/index.json?feed=team", "https://packages.example.com/index.json?feed=team/", false)]
    [InlineData("https://packages.example.com/*/", "https://packages.example.com/index.json?feed=team/", true)]
    // Here the question mark is a wildcard or a part of a name.
    [InlineData("https://packages.example.com/team?/", "https://packages.example.com/team1", true)]
    [InlineData("/packages/team?1/", "/packages/team?1", true)]
    public void AddressesAndWindowsFoldersMatchTheirPatterns(string pattern, string feed, bool matches) =>
        Assert.Equal(matches, NuGetConfiguration.MatchesFeed([pattern], feed));

    // This compares the feed that signed a package with a trusted one.
    [Theory]
    [InlineData("https://packages.example.com/v3/index.json/", "https://PACKAGES.example.com/v3/index.json", true)]
    [InlineData("https://packages.example.com/index.json/?feed=team", "https://packages.example.com/index.json?feed=team", true)]
    [InlineData("https://packages.example.com/index.json?feed=team/", "https://packages.example.com/index.json?feed=team", false)]
    [InlineData("https://packages.example.com/index.json?feed=team/", "https://packages.example.com/index.json", false)]
    [InlineData(@"C:\Packages\Team\", "c:/packages/team", true)]
    public void TwoAddressesNameTheSameFeed(string left, string right, bool same)
    {
        Assert.Equal(same, NuGetConfiguration.SameFeed(left, right));
        Assert.Equal(same, NuGetConfiguration.SameFeed(right, left));
    }

    [Fact]
    public async Task AFeedThatCapsItsPagesIsReadToTheEnd()
    {
        foreach (int i in Enumerable.Range(0, 6)) _fixture.Package("Sample.Other" + i, "1.0.0");
        _fixture.Package("System.Text.Json", "8.0.4");
        using var server = new FeedServer(_fixture.Feed) { Cap = 3 };
        string config = _fixture.Config($"<add key='tenant' value='{server.Index}' allowInsecureConnections='true' />");
        var (code, report) = await _fixture.ScanAsync("tenant", config);
        Assert.Equal(1, code);
        Assert.Equal(7, report.GetProperty("packages").GetArrayLength());
        Assert.Equal(["GHSA-8g4q-xg66-9fp4 System.Text.Json"], AuditFixture.Rules(report));
        Assert.Empty(AuditFixture.Blocking(report));

        // A server that promises more than it lists leaves a gap.
        _fixture.Services.Reply(Address, """{"resources":[{"@id":"https://packages.example.com/search","@type":"SearchQueryService"}]}""");
        foreach (string skip in new[] { "0", "1" })
            _fixture.Services.Reply($"https://packages.example.com/search?q=&skip={skip}&take=100&prerelease=true&semVerLevel=2.0.0",
                """{"totalHits":2,"data":[{"id":"Sample","version":"1.0.0"}]}""");
        var (packages, more) = await new NuGetFeed(Reader(), Address, null).ListAsync(default);
        Assert.Single(packages);
        Assert.True(more);
    }

    // The NuGet client reads both forms.
    [Fact]
    public async Task AResourceCanHaveSeveralTypes()
    {
        _fixture.Services.Reply(Address, """
            {"resources":[{"@id":"https://packages.example.com/flat","@type":["PackageBaseAddress/3.0.0","PackageBaseAddress/Versioned"]},
            {"@id":"https://packages.example.com/other","@type":"PackageBaseAddress/3.0.0"},
            {"@id":"https://packages.example.com/search","@type":["SearchQueryService","SearchQueryService/3.5.0"]},{"@id":"https://packages.example.com/x","@type":[]}]}
            """);
        _fixture.Services.Reply("https://packages.example.com/flat/sample/index.json", """{"versions":["1.0.0"]}""");
        var feed = new NuGetFeed(Reader(), Address, null);
        Assert.Equal(["1.0.0"], await feed.VersionsAsync("Sample", default));
        Assert.Equal("https://packages.example.com/flat", (await feed.ResourceAsync("PackageBaseAddress/Versioned", default))?.AbsoluteUri);
        foreach (string type in new[] { "SearchQueryService", "SearchQueryService/3.5.0" })
            Assert.Equal("https://packages.example.com/search", (await feed.ResourceAsync(type, default))?.AbsoluteUri);
        foreach (string wrong in new[] { "[7]", "7", "{}", """[["SearchQueryService"]]""" })
        {
            _fixture.Services.Reply(Address, $$"""{"resources":[{"@id":"https://packages.example.com/search","@type":{{wrong}}}]}""");
            await Unavailable("not a NuGet V3 feed", () => new NuGetFeed(Reader(), Address, null).ResourceAsync("SearchQueryService", default));
        }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""{"versions":[7]}""")]
    [InlineData("""{"versions":[null]}""")]
    [InlineData("""{"versions":["1.0.0",""]}""")]
    [InlineData("""{"versions":["latest"]}""")]
    public async Task AnUnexpectedListOfVersionsIsNotAFreeId(string answer)
    {
        _fixture.Services.Reply(Address, """{"resources":[{"@id":"https://packages.example.com/flat","@type":"PackageBaseAddress/3.0.0"}]}""");
        _fixture.Services.Reply("https://packages.example.com/flat/sample/index.json", answer);
        await Unavailable("unexpected answer", () => new NuGetFeed(Reader(), Address, null).VersionsAsync("Sample", default));
        Assert.Empty(await new NuGetFeed(Reader(), Address, null).VersionsAsync("Missing", default));
        _fixture.Services.Reply("https://packages.example.com/flat/sample/index.json", """{"versions":["1.0","2.0.0-RC.1"]}""");
        Assert.Equal(["1.0.0", "2.0.0-RC.1"], (await new NuGetFeed(Reader(), Address, null).VersionsAsync("Sample", default)).Order());
    }

    [Fact]
    public async Task ACredentialOnlyGoesToItsOwnFeed()
    {
        var credential = new FeedCredential(new Uri(Address), "reader", Password);
        Assert.DoesNotContain(Password, credential.ToString());
        _fixture.Services.Route("https://packages.example.com/file", (_, _) => Redirect("https://cdn.example.net/file"));
        _fixture.Services.Reply("https://cdn.example.net/file", "{}");
        Assert.NotNull(await Reader().JsonAsync(new Uri("https://packages.example.com/file"), credential, default));
        Assert.Equal(["Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("reader:" + Password)), null],
            _fixture.Services.Requests.Select(request => request.Authorization));

        _fixture.Services.Route("https://packages.example.com/plain", (_, _) => Redirect("http://cdn.example.net/file"));
        await Unavailable("does not use https", () => Reader().JsonAsync(new Uri("https://packages.example.com/plain"), credential, default));
        _fixture.Services.Route("https://packages.example.com/loop", (_, _) => Redirect("/loop"));
        await Unavailable("redirected", () => Reader().JsonAsync(new Uri("https://packages.example.com/loop"), credential, default));
        await Unavailable("contains a credential", () => Reader().JsonAsync(new Uri($"https://reader:{Password}@packages.example.com/"), null, default));

        static HttpResponseMessage Redirect(string location) =>
            new(HttpStatusCode.Found) { Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) } };
    }

    [Fact]
    public async Task ReadsAreBoundedAndRetriedAndStopWhenCancelled()
    {
        var address = new Uri("https://packages.example.com/data");
        int calls = 0;
        _fixture.Services.Route(address.AbsoluteUri, (_, _) => ++calls < 3 ? new(HttpStatusCode.TooManyRequests)
            { Headers = { RetryAfter = new(TimeSpan.Zero) } } : RecordedServices.Json("""{"ok":true}"""));
        Assert.True((await Reader().JsonAsync(address, null, default))!.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(3, calls);

        // 2 GiB of zeros in a small answer.
        _fixture.Services.Route(address.AbsoluteUri, (_, _) => new(HttpStatusCode.OK) { Content = Compressed(new byte[1024 * 1024]) });
        await Unavailable("more data than expected", () => Reader().DownloadAsync(address, null, new MemoryStream(), 1024, default));
        _fixture.Services.Reply(address.AbsoluteUri, new string('[', 100) + new string(']', 100));
        await Unavailable("valid JSON", () => Reader().JsonAsync(address, null, default));
        _fixture.Services.Route(address.AbsoluteUri, (_, _) => throw new HttpRequestException("reader:" + Password));
        await Unavailable("cannot be reached", () => Reader().JsonAsync(address, null, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Reader().JsonAsync(address, null, new CancellationToken(true)));

        static HttpContent Compressed(byte[] data)
        {
            using var stream = new MemoryStream();
            using (var zip = new GZipStream(stream, CompressionLevel.Fastest)) zip.Write(data);
            return new ByteArrayContent(stream.ToArray()) { Headers = { ContentEncoding = { "gzip" } } };
        }
    }

    [Fact]
    public async Task AFeedCannotNameAFileOutsideTheWorkspace()
    {
        _fixture.Services.Reply(Address, """
            {"resources":[{"@id":"https://packages.example.com/search?key=1","@type":"SearchQueryService/3.5.0"},{"@id":"https://packages.example.com/flat","@type":"PackageBaseAddress/3.0.0"}]}
            """);
        const string search = "https://packages.example.com/search?key=1&q=&skip=0&take=100&prerelease=true&semVerLevel=2.0.0";
        foreach (string item in new[] { """{"id":"../../escape","version":"1.0.0"}""", """{"id":"Sample","version":"../1.0.0"}""", """{"id":"Sample"}""", "7" })
        {
            _fixture.Services.Reply(search, $$"""{"data":[{{item}}]}""");
            await Unavailable("unexpected answer", () => new NuGetFeed(Reader(), Address, null).ListAsync(default));
        }
        _fixture.Services.Reply(search, """{"data":[{"id":"Sample","version":"1.0"}]}""");
        _fixture.Services.Reply(search.Replace("skip=0", "skip=1"), """{"totalHits":1,"data":[]}""");
        var (packages, more) = await new NuGetFeed(Reader(), Address, null).ListAsync(default);
        Assert.Equal(("Sample", "1.0.0"), Assert.Single(packages));
        Assert.False(more);
        await Unavailable("does not have this package", () => new NuGetFeed(Reader(), Address, null)
            .DownloadAsync("Sample", "1.0.0", Path.Combine(_fixture.Root, "sample.nupkg"), default));
        await Unavailable("not a NuGet V3 feed", () => new NuGetFeed(Reader(), "https://packages.example.com/nuget", null).ListAsync(default));
    }

    [Fact]
    public void TheConfigurationKeepsAddressesAndPasswordsOutOfReports()
    {
        string file = _fixture.Config("<add key='tenant' value='https://packages.example.com/key-sentinel/index.json'/>", Credentials("tenant"));
        var configuration = new NuGetConfiguration(file);
        Assert.Equal("tenant (packages.example.com)", configuration.Describe("https://packages.example.com/key-sentinel/index.json/"));
        Assert.Equal("other.example.com", configuration.Describe("https://other.example.com/key-sentinel"));
        Assert.Equal("private (local folder)", configuration.Describe(_fixture.Feed));
        Assert.Equal(Password, configuration.Credential("tenant")!.Password);
        Assert.Null(configuration.Credential("private"));

        // An encrypted password belongs to one Windows user.
        if (OperatingSystem.IsWindows()) return;
        string encrypted = File.ReadAllText(file).Replace("ClearTextPassword", "Password").Replace(Password, "AQAAANCMnd8");
        var error = Assert.Throws<UnavailableException>(() => new NuGetConfiguration(_fixture.Write("encrypted.config", encrypted)).Credential("tenant"));
        Assert.DoesNotContain("AQAAANCMnd8", error.Message);
    }

    // The copy for a restore must mean the same to NuGet as the files that it replaces.
    [Fact]
    public void CombinesConfigurationFilesLikeNuGet()
    {
        string Settings(string folder, string text)
        {
            Directory.CreateDirectory(Path.Combine(_fixture.Root, folder));
            return _fixture.Write(Path.Combine(folder, "NuGet.Config"), $"<configuration>{text}</configuration>");
        }
        string near = Settings("near", """
            <config><add key="http_proxy" value="http://near.example.com" /></config>
            <packageSources><add key="Shared" value="../near feed" /><add key="near" value="https://near.example.com/index.json" protocolVersion="3" /></packageSources>
            <disabledPackageSources><clear /><add key="near" value="true" /></disabledPackageSources>
            <packageSourceCredentials><near><add key="Username" value="near" /><add key="ClearTextPassword" value="%SUPER_TEST_FEED%" /></near><Middle><add key="Username" value="other" /><add key="ClearTextPassword" value="old" /></Middle></packageSourceCredentials>
            <packageSourceMapping><packageSource key="shared"><package pattern="Near.*" /></packageSource></packageSourceMapping>
            """);
        string middle = Settings("middle", """
            <config><add key="http_proxy" value="http://middle.example.com" /><add key="maxHttpRequestsPerSource" value="3" /></config>
            <packageSources><clear /><add key="shared" value="https://middle.example.com/index.json" /><add key="middle" value="feed" /><add key="My feed" value="https://my.example.com/index.json" /></packageSources>
            <disabledPackageSources><add key="middle" value="true" /></disabledPackageSources>
            <packageSourceCredentials><near><add key="Username" value="middle" /><add key="ClearTextPassword" value="old" /></near><middle><add key="Username" value="reader" /><add key="ClearTextPassword" value="old" /></middle><My_x0020_feed><add key="Username" value="me" /><add key="ClearTextPassword" value="old" /></My_x0020_feed></packageSourceCredentials>
            <packageSourceMapping><packageSource key="shared"><package pattern="Middle.*" /></packageSource><packageSource key="middle"><package pattern="*" /></packageSource></packageSourceMapping>
            <fallbackPackageFolders><add key="folder" value="packages" /></fallbackPackageFolders>
            """);
        string far = Settings("far", """
            <packageSources><add key="far" value="https://far.example.com/index.json" /></packageSources>
            <fallbackPackageFolders><add key="folder" value="lost" /><add key="more" value="more" /></fallbackPackageFolders>
            """);

        var copy = NuGetConfiguration.Merge([near, middle, far]);
        // The copy names the variable and not the password that is in it.
        Assert.Contains("%SUPER_TEST_FEED%", copy.ToString());
        string file = Path.Combine(_fixture.Root, "copy.config");
        copy.Save(file);
        string[] expected = Read(NuGet.Configuration.Settings.LoadSettingsGivenConfigPaths([near, middle, far]));
        Assert.Contains(expected, line => line.StartsWith("Shared", StringComparison.Ordinal) && line.Contains("near feed"));
        Assert.DoesNotContain(expected, line => line.StartsWith("far", StringComparison.Ordinal));
        // Middle is no other spelling of middle for the credentials.
        foreach (var (feed, user) in new[] { ("middle", "reader"), ("My feed", "me") })
            Assert.Contains(expected, line => line.StartsWith(feed, StringComparison.Ordinal) && line.EndsWith($"{user} old"));
        Assert.Equal(expected, Read(NuGet.Configuration.Settings.LoadSpecificSettings(_fixture.Root, "copy.config")));

        static string[] Read(NuGet.Configuration.ISettings settings)
        {
            var mapping = NuGet.Configuration.PackageSourceMapping.GetPackageSourceMapping(settings);
            return
            [
                .. new NuGet.Configuration.PackageSourceProvider(settings).LoadPackageSources().Select(source =>
                    $"{source.Name} {source.Source} {source.ProtocolVersion} {source.IsEnabled} {source.Credentials?.Username} {source.Credentials?.PasswordText}"),
                .. NuGet.Configuration.SettingsUtility.GetFallbackPackageFolders(settings),
                .. new[] { "Near.A", "Middle.A", "Other" }.Select(id => string.Join(' ', mapping.GetConfiguredPackageSources(id))),
                .. new[] { "http_proxy", "maxHttpRequestsPerSource" }.Select(key => NuGet.Configuration.SettingsUtility.GetConfigValue(settings, key) ?? "")
            ];
        }
    }

    private WebReader Reader() => new(new HttpClient(_fixture.Services, disposeHandler: false));

    private static async Task Unavailable(string message, Func<Task> action)
    {
        var error = await Assert.ThrowsAsync<UnavailableException>(action);
        Assert.Contains(message, error.Message);
        Assert.DoesNotContain("sentinel", error.ToString());
    }
}
