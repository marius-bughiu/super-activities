using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using NuGet.Versioning;
using Super.Cli.Dependencies;
using Xunit;

namespace Super.Cli.Tests.Dependencies;

public sealed class AdvisoryTests : IDisposable
{
    private readonly RecordedServices _services = new();
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Super advisories ");
    private OsvApi Osv(params string[] privateIds) => new(new WebReader(new HttpClient(_services, disposeHandler: false)), privateIds);

    public void Dispose()
    {
        _services.Dispose();
        _root.Delete(recursive: true);
    }

    private static AuditPackage Package(string id, string version) => new(new(id, version, null, "unsigned", null, null, [], []));

    [Fact]
    public async Task OsvFollowsPagesAndKeepsTheOrderOfThePackages()
    {
        int page = 0;
        _services.Route(RecordedServices.Osv + "querybatch", (_, body) =>
        {
            var queries = JsonNode.Parse(body)!["queries"]!.AsArray();
            Assert.All(queries, query => Assert.Equal("NuGet", (string?)query!["package"]!["ecosystem"]));
            // The first page of the second package holds only a token.
            return RecordedServices.Json(page++ == 0 ? """{"results":[{},{},{"next_page_token":"next"},{"vulns":[{"id":"GHSA-8g4q-xg66-9fp4"}],"next_page_token":"more"}]}"""
                : (string?)queries.Single()!["page_token"] == "next" ? """{"results":[{"vulns":[{"id":"GHSA-8g4q-xg66-9fp4"},{"id":"MAL-2024-1"}]}]}""" : "{}");
        });
        _services.Reply(RecordedServices.Osv + "vulns/MAL-2024-1", """{"id":"MAL-2024-1","summary":"Malicious code"}""");
        var result = await Osv().FindAsync([Package("A", "1.0.0"), Package("B", "1.0.0")], default);
        Assert.Equal(2, page);
        Assert.False(result[0].HasData);
        Assert.Empty(result[0].Found);
        Assert.True(result[1].HasData);
        Assert.Equal(["GHSA-8g4q-xg66-9fp4 High", "MAL-2024-1 Critical"], result[1].Found.Select(advisory => $"{advisory.Id} {advisory.Severity}").Order());
        // The IDs of Linux distributions and container images stay out.
        Assert.Equal(["CVE-2024-43485"], result[1].Found.Single(advisory => advisory.Id[0] == 'G').Aliases);
    }

    [Fact]
    public async Task OsvNeverHearsAPrivateIdAndSplitsLargeProjects()
    {
        var result = await Osv("Contoso.*").FindAsync([Package("Contoso.Payroll", "1.0.0"), Package("System.Text.Json", "8.0.4")], default);
        Assert.Equal((false, true), (result[0].HasData, result[0].Withheld));
        Assert.Single(result[1].Found);
        Assert.False(result[1].Withheld);
        Assert.DoesNotContain(_services.Requests, request => request.Body.Contains("Contoso"));

        _services.Requests.Clear();
        await Osv().FindAsync(Enumerable.Range(0, 501).Select(i => Package("Sample" + i, "1.0.0")).ToArray(), default);
        Assert.Equal([1000, 2], _services.Requests.Select(request => JsonNode.Parse(request.Body)!["queries"]!.AsArray().Count));
    }

    [Fact]
    public async Task AnAdvisoryWithoutARecordStillCountsAndAWithdrawnOneDoesNot()
    {
        string record = RecordedServices.Osv + "vulns/GHSA-8g4q-xg66-9fp4";
        _services.Reply(record, HttpStatusCode.BadRequest);
        var advisory = Assert.Single((await Osv().FindAsync([Package("System.Text.Json", "8.0.4")], default))[0].Found);
        Assert.Null(advisory.Severity);
        Assert.True(advisory.Unread);
        foreach (string other in new[] { """{"id":"GHSA-other"}""", """{"id":"GHSA-other","withdrawn":"2025-01-01T00:00:00Z"}""", """{"withdrawn":"2025-01-01T00:00:00Z"}""" })
        {
            _services.Reply(record, other);
            advisory = Assert.Single((await Osv().FindAsync([Package("System.Text.Json", "8.0.4")], default))[0].Found);
            Assert.Equal(("GHSA-8g4q-xg66-9fp4", true), (advisory.Id, advisory.Unread));
        }
        // The report has its own text for an advisory without a summary.
        _services.Reply(record, """{"id":"GHSA-8g4q-xg66-9fp4","summary":" ","database_specific":{"severity":"HIGH"}}""");
        advisory = Assert.Single((await Osv().FindAsync([Package("System.Text.Json", "8.0.4")], default))[0].Found);
        Assert.Equal((Severity.High, null), (advisory.Severity, advisory.Summary));
        _services.Reply(record, """{"id":"GHSA-8g4q-xg66-9fp4","withdrawn":"2025-01-01T00:00:00Z"}""");
        Assert.Empty((await Osv().FindAsync([Package("System.Text.Json", "8.0.4")], default))[0].Found);
    }

    // A field that is no time withdraws nothing. Online the advisory stays, and a snapshot with it cannot be used.
    [Theory]
    [InlineData("\"\"", null)]
    [InlineData("\"not-a-date\"", null)]
    [InlineData("\"2025-01-01\"", null)]
    [InlineData("\"2025-13-01T00:00:00Z\"", null)]
    [InlineData("\"2025-01-01T00:00:00Z later\"", null)]
    [InlineData("true", null)]
    [InlineData("null", false)]
    [InlineData("\"2025-01-01T00:00:00Z\"", true)]
    [InlineData("\"2025-01-01T00:00:00.123456789Z\"", true)]
    public async Task OnlyATimeWithdrawsAnAdvisory(string field, bool? withdrawn)
    {
        AuditPackage[] packages = [Package("System.Text.Json", "8.0.4")];
        string text = $$"""{"id":"GHSA-8g4q-xg66-9fp4","withdrawn":{{field}},"affected":[{"package":{"name":"System.Text.Json","ecosystem":"NuGet"},"versions":["8.0.4"]}]}""";
        _services.Reply(RecordedServices.Osv + "vulns/GHSA-8g4q-xg66-9fp4", text);
        var online = (await Osv().FindAsync(packages, default))[0].Found;
        Assert.Equal(withdrawn == true ? [] : [withdrawn == null], online.Select(advisory => advisory.Unread));

        string file = Path.Combine(_root.FullName, "osv.zip");
        Archive(file, ("GHSA-1.json", text));
        if (withdrawn == null) await Assert.ThrowsAsync<UnavailableException>(() => new OsvArchive(file).FindAsync(packages, default));
        else Assert.Equal(withdrawn == true ? 0 : 1, (await new OsvArchive(file).FindAsync(packages, default))[0].Found.Count);
        // It says nothing about the other packages.
        Assert.Empty((await new OsvArchive(file).FindAsync([Package("Sample", "1.0.0")], default))[0].Found);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"results":[]}""")]
    [InlineData("""{"results":[7,7]}""")]
    [InlineData("""{"results":[{"vulns":[{"id":"../../\u001b"}]},{}]}""")]
    [InlineData("""{"results":[{"next_page_token":"again"},{}]}""")]
    public async Task AnUnexpectedAnswerIsAFailedCheck(string answer)
    {
        var endless = JsonNode.Parse(answer)!["results"] is JsonArray { Count: 2 } list && list[0] is JsonObject first && first.ContainsKey("next_page_token");
        _services.Route(RecordedServices.Osv + "querybatch", (_, body) => RecordedServices.Json(
            endless && JsonNode.Parse(body)!["queries"]!.AsArray().Count == 1 ? """{"results":[{"next_page_token":"again"}]}""" : answer));
        await Assert.ThrowsAsync<UnavailableException>(() => Osv().FindAsync([Package("A", "1.0.0")], default));
    }

    [Theory]
    [InlineData("8.0.4", 1)]
    [InlineData("8.0.5", 0)]
    [InlineData("6.0.10-rc.1", 1)]
    [InlineData("7.0.0", 0)]
    [InlineData("8.0.4.0", 1)]
    public async Task BothOfflineSourcesMatchTheSameVersions(string version, int count)
    {
        string file = Path.Combine(_root.FullName, "osv.zip");
        Archive(file, ("GHSA-8g4q-xg66-9fp4.json", AuditFixture.Data("advisories/osv-GHSA-8g4q-xg66-9fp4.json")), ("notes.txt", "ignored"),
            ("GHSA-0.json", """{"id":"GHSA-0","withdrawn":"2025-01-01T00:00:00Z","affected":[{"package":{"name":"Sample","ecosystem":"NuGet"}}]}"""),
            ("GHSA-1.json", """{"id":"GHSA-1","affected":[{"package":{"name":"System.Text.Json","ecosystem":"npm"},"ranges":[{"type":"SEMVER","events":[{"introduced":"0"}]}]}]}"""));
        var packages = new[] { Package("system.text.json", version), Package("Sample", "1.0.0") };
        var found = await new OsvArchive(file).FindAsync(packages, default);
        Assert.Equal(count, found[0].Found.Count);
        Assert.True(found[0].HasData);
        Assert.False(found[1].HasData);

        using var document = JsonDocument.Parse(AuditFixture.Data("advisories/nuget-base.json"));
        IReadOnlyList<JsonElement> pages = [document.RootElement.Clone(), JsonDocument.Parse("[]").RootElement];
        var other = await new NuGetAdvisories("nuget.org", _ => Task.FromResult(pages)).FindAsync(packages, default);
        // The range of nuget.org ends at the last affected version, [6.0.0, 6.0.9]. A preview of the fix lies between.
        Assert.Equal(version == "6.0.10-rc.1" ? 0 : count, other[0].Found.Count(advisory => advisory.Id == "GHSA-8g4q-xg66-9fp4"));
    }

    [Fact]
    public void ReadsOpenAndClosedRanges()
    {
        using var record = JsonDocument.Parse("""
            {"affected":[{"ranges":[{"type":"GIT","events":[{"introduced":"0"}]}]},{"package":{"name":"A","ecosystem":"NuGet"},"versions":["9.0"],"ranges":[
              {"type":"GIT","events":[{"introduced":"0"}]},
              {"type":"ECOSYSTEM","events":[{"introduced":"0"},{"last_affected":"1.5.0"},{"introduced":"3.0.0"}]}]}]}
            """);
        var range = Assert.Single(OsvRecord.Affected(record.RootElement, _ => true));
        Assert.Equal([true, false, true, true], new[] { "1.5.0", "1.5.1", "3.0.0", "9.0.0" }.Select(version => range.Includes(NuGetVersion.Parse(version))));
        Assert.Empty(OsvRecord.Affected(record.RootElement, _ => false));
    }

    [Theory]
    [InlineData("""[{"introduced":"1.0.0"},{"limit":"2.0.0"}]""", "1.0.0 1.9.9")]
    [InlineData("""[{"limit":"2.0.0"},{"introduced":"0"}]""", "0.1.0 1.0.0 1.9.9")]
    // A version counts if it is below one of the limits.
    [InlineData("""[{"introduced":"1.0.0"},{"limit":"1.5.0"},{"limit":"2.0.0"}]""", "1.0.0 1.9.9")]
    [InlineData("""[{"introduced":"2.0.0"},{"limit":"1.5.0"},{"limit":"*"}]""", "2.0.0 3.0.0")]
    [InlineData("""[{"introduced":"0"},{"last_affected":"2.0.0"},{"limit":"2.0.0"}]""", "0.1.0 1.0.0 1.9.9")]
    [InlineData("""[{"introduced":"0"},{"fixed":"1.0.0"},{"limit":"3.0.0"}]""", "0.1.0")]
    // The order in the file has no meaning.
    [InlineData("""[{"introduced":"0"},{"introduced":"2.0.0"},{"fixed":"1.0.0"},{"fixed":"3.0.0"}]""", "0.1.0 2.0.0")]
    [InlineData("""[{"fixed":"1.0.0"},{"introduced":"0"}]""", "0.1.0")]
    public void EvaluatesTheChangesOfARangeAsTheSchemaSays(string events, string affected)
    {
        using var record = JsonDocument.Parse($$"""{"affected":[{"package":{"name":"A","ecosystem":"NuGet"},"ranges":[{"type":"SEMVER","events":{{events}}}]}]}""");
        var package = Assert.Single(OsvRecord.Affected(record.RootElement, _ => true));
        Assert.Equal(affected, string.Join(' ', new[] { "0.1.0", "1.0.0", "1.9.9", "2.0.0", "3.0.0" }.Where(version => package.Includes(NuGetVersion.Parse(version)))));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"id":"\u001b","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"versions":["1.0.0"]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"ranges":[{"type":"SEMVER","events":[{"introduced":"x"}]}]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"ranges":[{"type":"SEMVER","events":[{"introduced":"0"},{"paused":"2.0.0"}]}]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"ranges":[{"type":"SEMVER","events":[{"introduced":null}]}]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":{"package":{"name":"A","ecosystem":"NuGet"},"versions":["1.0.0"]}}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"versions":"1.0.0"}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"versions":[null]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"versions":["0.9.0","latest"]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"versions":[1]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"versions":null}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"ranges":null}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"versions":["0.9.0"],"ranges":null}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"ranges":[{"type":"SEMVER","events":null}]}]}""")]
    // Without these checks, the record would affect no version at all.
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"ranges":[{"type":null,"events":[{"introduced":"0"}]}]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"ranges":[{"type":"semver","events":[{"introduced":"0"}]}]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"ranges":[{"type":"DATE","events":[{"introduced":"0"}]}]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"ranges":[{"type":"SEMVER"}]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"ranges":[{"type":"SEMVER","events":[]}]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"ranges":[{"type":"ECOSYSTEM","events":[{"fixed":"2.0.0"}]}]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":"NuGet"},"ranges":[{"type":"SEMVER","events":[{},{"introduced":"2.0.0"}]}]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A","ecosystem":null},"versions":["1.0.0"]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":"A"},"versions":["1.0.0"]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":{"name":null,"ecosystem":"NuGet"},"versions":["1.0.0"]}]}""")]
    [InlineData("""{"id":"GHSA-1","affected":[{"package":null,"versions":["1.0.0"]}]}""")]
    public async Task ADamagedArchiveIsAFailedCheck(string record)
    {
        string file = Path.Combine(_root.FullName, "osv.zip");
        Archive(file, ("GHSA-1.json", record));
        await Assert.ThrowsAsync<UnavailableException>(() => new OsvArchive(file).FindAsync([Package("A", "1.0.0")], default));
        await Assert.ThrowsAsync<OperationCanceledException>(() => new OsvArchive(file).FindAsync([Package("A", "1.0.0")], new CancellationToken(true)));
    }

    [Fact]
    public async Task AFeedWithoutUsableVulnerabilityDataIsAFailedCheck()
    {
        var web = new WebReader(new HttpClient(_services, disposeHandler: false));
        foreach (string pages in new[] { "[]", "{}", """[{"@id":7}]""", """[{"@id":"relative"}]""", "[" + string.Join(',', Enumerable.Repeat("""{"@id":"https://x"}""", 17)) + "]" })
        {
            _services.Reply("https://api.nuget.org/v3/vulnerabilities/index.json", pages);
            await Assert.ThrowsAsync<UnavailableException>(() => NuGetAdvisories.DownloadAsync(web, new NuGetFeed(web, Audit.NuGetOrg, null), default));
        }
        _services.Reply(Audit.NuGetOrg, """{"resources":[]}""");
        await Assert.ThrowsAsync<UnavailableException>(() => NuGetAdvisories.DownloadAsync(web, new NuGetFeed(web, Audit.NuGetOrg, null), default));
    }

    [Theory]
    [InlineData("""{"a":[{"url":"https://example.com/\u001b","severity":2,"versions":"*"}]}""")]
    [InlineData("""{"a":{"url":"https://github.com/advisories/GHSA-1","severity":2,"versions":"*"}}""")]
    [InlineData("""{"a":null}""")]
    [InlineData("""[{"a":[]}]""")]
    [InlineData("7")]
    [InlineData("null")]
    public async Task AVulnerabilityPageOfAnotherShapeIsAFailedCheck(string page)
    {
        using var document = JsonDocument.Parse(page);
        IReadOnlyList<JsonElement> pages = [document.RootElement];
        await Assert.ThrowsAsync<UnavailableException>(() => new NuGetAdvisories("x", _ => Task.FromResult(pages)).FindAsync([Package("A", "1.0.0")], default));
    }

    private static void Archive(string file, params (string Name, string Text)[] entries)
    {
        using var archive = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (name, text) in entries)
            using (var writer = new StreamWriter(archive.CreateEntry(name).Open())) writer.Write(text);
    }
}
