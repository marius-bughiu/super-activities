using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Cli.Tests.Dependencies;
using Super.Governance.Activities.Tests;
using Xunit;

namespace Super.Cli.Tests.Scan;

/// <summary>The archives have the folders that packages of Studio 20.10 to 25.0 on nuget.org have.</summary>
public sealed class PackageTests : IDisposable
{
    private const string Dependency = "<dependency id=\"UiPath.System.Activities\" version=\"[24.10.3]\" /><dependency id=\"M.Super.Extensions\" version=\"[2.0.0]\" />";
    private readonly ScanFixture _fixture = new();
    private string Feed => Path.Combine(_fixture.Root, "feed");

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task MarksWhatACompiledPackageCannotShow()
    {
        _fixture.Package("Orders", "net8.0-windows7.0", Dependency,
            ("content/project.json", ScanFixture.Manifest(dotNet: null, studio: "24.10.3.0")), ("lib/net8.0-windows7.0/Orders.dll", "code"),
            ("content/.settings/Release/settings-0123456789abcdef.json", """{ "Super.Extensions.FailureThreshold": "5" }"""),
            ("content/Data/settings.json", $$"""{ "Erp": { "Url": "https://erp.contoso.com/api", "Password": "{{Synthetic.Get("password")}}" } }"""));
        _fixture.Package("Library", "net8.0", "", ("lib/net8.0/Library.dll", "code"));
        var scan = await _fixture.ScanAsync(1, "--feed", Feed);

        const string id = "feed/Orders.1.2.0.nupkg";
        Assert.Equal([id], scan.Ids);
        Assert.Equal(1, scan.Report.GetProperty("otherPackages").GetInt32());
        Assert.Equal(["package", "none"], [scan.Process(id).GetProperty("kind").GetString()!, scan.Process(id).GetProperty("sources").GetString()!]);
        Assert.Equal(["windows", "net8.0", "24.10", "1.2.0"], [scan.Fact(id, "compatibility"), scan.Fact(id, "dotNet"), scan.Fact(id, "minimumRobotVersion"), scan.Fact(id, "version")]);
        Assert.Equal(["M.Super.Extensions 2.0.0", "UiPath.System.Activities 24.10.3"], scan.Items(id, "dependencies").Select(item => $"{item.GetProperty("id")} {item.GetProperty("version")}"));
        foreach (string path in new[] { "superInitializeFirst", "hosts/workflows", "secrets/workflows", "analysis" }) Assert.Equal("unavailable", scan.Fact(id, path));
        Assert.Equal("unavailable", Assert.Single(scan.Items(id, "entryPoints")).GetProperty("superInitialize").GetString());
        // The package still has its configuration files.
        Assert.Equal(["https://erp.contoso.com 1"], scan.Hosts(id, "configuration"));
        Assert.Equal(["SUPER-SEC-002 Data/settings.json Erp.Password: password"], scan.Secrets(id, "configuration"));
        Assert.Equal("5", Assert.Single(scan.Items(id, "superSettings")).GetProperty("value").GetString());
        string row = Assert.Single(scan.Csv.Split("\r\n"), line => line.Contains("feed/Orders", StringComparison.Ordinal));
        Assert.Equal(5, row.Split("\"(unavailable)\"").Length - 1); // Three facts and both columns of the analyzer.
        Assert.False(Synthetic.Reveals(scan.Json + scan.Csv + scan.Sarif + scan.Output));
    }

    [Fact]
    public async Task ReadsTheWorkflowsThatAPackageContains()
    {
        string workflow = ScanFixture.Workflow($"<ui:HttpClient EndPoint=\"https://orders.contoso.com/api\" Password=\"{Synthetic.Get("password")}\" />", initialized: true);
        _fixture.Package("Legacy", ".NETFramework4.6.1", Dependency, ("lib/net45/project.json", ScanFixture.Manifest(target: null, dotNet: null, studio: "20.10.6.0")), ("lib/net45/Main.xaml", workflow));
        _fixture.Package("Included", "net6.0", Dependency, ("content/project.json", ScanFixture.Manifest("Portable", dotNet: null)), ("content/Main.xaml", workflow), ("lib/net6.0/Included.dll", "code"));
        var scan = await _fixture.ScanAsync(1, "--feed", Feed);
        foreach (string id in new[] { "feed/Legacy.1.2.0.nupkg", "feed/Included.1.2.0.nupkg" })
        {
            Assert.Equal("included", scan.Process(id).GetProperty("sources").GetString());
            Assert.Equal("True", scan.Fact(id, "superInitializeFirst"));
            Assert.Equal(["https://orders.contoso.com 1"], scan.Hosts(id, "workflows"));
            Assert.Single(scan.Secrets(id, "workflows"));
            Assert.Equal(2, scan.Items(id, "dependencies").Length);
        }
        Assert.Equal(["windows-legacy", "net461", "absent"], new[] { "compatibility", "dotNet", "minimumRobotVersion" }.Select(path => scan.Fact("feed/Legacy.1.2.0.nupkg", path)));
        Assert.Equal(["cross-platform", "net6.0", "22.4"], new[] { "compatibility", "dotNet", "minimumRobotVersion" }.Select(path => scan.Fact("feed/Included.1.2.0.nupkg", path)));
    }

    // Studio publishes no test cases, and a file can be excluded by hand. That makes no compiled package out of the rest.
    [Theory]
    [InlineData("lib/net45/", "Legacy", ".NETFramework4.6.1")]
    [InlineData("content/", "Windows", "net8.0")]
    public async Task ReadsAPackageWithoutSomeOfItsWorkflows(string folder, string target, string group)
    {
        string workflow = ScanFixture.Workflow($"<ui:HttpClient EndPoint=\"https://orders.contoso.com/api\" Password=\"{Synthetic.Get("password")}\" />", initialized: true);
        static string Manifest(string target, string more) => ScanFixture.Manifest(target).Replace("\"outputType\": \"Process\"", "\"outputType\": \"Process\"" + more, StringComparison.Ordinal);
        const string test = ", \"fileInfoCollection\": [ { \"testCaseId\": \"1\", \"fileName\": \"Tests\\\\Case1.xaml\" }, { \"testCaseId\": \"2\", \"fileName\": \"Tests\\\\Case2.cs\" } ]";
        _fixture.Package("Tested", group, Dependency, (folder + "project.json", Manifest(target, test)), (folder + "Main.xaml", workflow));
        _fixture.Package("Gone", group, Dependency, (folder + "Main.xaml", workflow), (folder + "project.json",
            Manifest(target, "").Replace("{ \"filePath\": \"Main.xaml\" }", "{ \"filePath\": \"Main.xaml\" }, { \"filePath\": \"Gone.xaml\" }", StringComparison.Ordinal)));
        _fixture.Package("Library", group, Dependency, (folder + "project.json", ScanFixture.Manifest(target, type: "Library")), (folder + "Main.xaml", workflow));
        _fixture.Package("Damaged", group, Dependency, (folder + "project.json", "{"), (folder + "Main.xaml", workflow));
        var scan = await _fixture.ScanAsync(1, "--feed", Feed);
        foreach (string id in scan.Ids)
        {
            Assert.Equal("included", scan.Process(id).GetProperty("sources").GetString());
            Assert.Equal(["SUPER-SEC-001 Main.xaml line 8: password"], scan.Secrets(id, "workflows"));
            Assert.Equal(["https://orders.contoso.com 1"], scan.Hosts(id, "workflows"));
        }
        Assert.Equal(4, scan.Ids.Length);
        Assert.Equal(["unknown", "unknown: missing", "absent", "True"], new[] { "Damaged", "Gone", "Library", "Tested" }.Select(name => scan.Fact($"feed/{name}.1.2.0.nupkg", "superInitializeFirst")));
        Assert.Equal(["Main.xaml first", "Tests/Case1.xaml unavailable", "Tests/Case2.cs unavailable"],
            scan.Items("feed/Tested.1.2.0.nupkg", "entryPoints").Select(entry => $"{entry.GetProperty("file")} {entry.GetProperty("superInitialize")}"));
        Assert.Empty(Scan.Texts(scan.Process("feed/Tested.1.2.0.nupkg")));
        Assert.Equal(["Gone.xaml: The entry point does not exist."], Scan.Texts(scan.Process("feed/Gone.1.2.0.nupkg")));
    }

    [Fact]
    public async Task OneClosedFolderCostsOnlyItsPackages()
    {
        _fixture.Package("Good", "net8.0", Dependency, ("content/project.json", ScanFixture.Manifest()));
        string closed = Directory.CreateDirectory(Path.Combine(Feed, "closed")).FullName;
        Directory.CreateDirectory(Path.Combine(Feed, "open"));
        File.Copy(Path.Combine(Feed, "Good.1.2.0.nupkg"), Path.Combine(Feed, "open", "Other.1.2.0.NUPKG"));
        if (!_fixture.Restrict(closed, UnixFileMode.None)) return;
        var scan = await _fixture.ScanAsync(3, "--feed", Feed);
        Assert.Equal(["feed/Good.1.2.0.nupkg", "feed/open/Other.1.2.0.NUPKG"], scan.Ids);
        Assert.Equal(["feed/closed: The folder cannot be read."], scan.Problems);
    }

    // Two targets, or a list of dependencies for another one, leave the project inside as the only source.
    [Fact]
    public async Task DoesNotGuessBetweenTargets()
    {
        _fixture.Package("Two", "net8.0", Dependency, ("content/project.json", ScanFixture.Manifest("Portable", dotNet: null)), ("lib/net6.0/a.dll", ""), ("lib/net8.0/a.dll", ""));
        _fixture.Package("Other", "net48", Dependency, ("content/project.json", ScanFixture.Manifest("Portable", dotNet: "net8.0")));
        _fixture.Package("Old", "net8.0", Dependency, ("content/project.json", ScanFixture.Manifest("Portable", dotNet: "net6.0")), ("lib/net8.0/a.dll", ""));
        var scan = await _fixture.ScanAsync(0, "--feed", Feed);
        Assert.Equal("unknown", scan.Fact("feed/Two.1.2.0.nupkg", "dotNet"));
        Assert.Equal("net8.0", scan.Fact("feed/Other.1.2.0.nupkg", "dotNet"));
        // The project says .NET 6 and the code needs .NET 8, so neither the version nor a Robot for it is certain.
        foreach (string fact in new[] { "dotNet", "minimumRobotVersion" }) Assert.Equal("unknown: net6.0", scan.Fact("feed/Old.1.2.0.nupkg", fact));
        foreach (string id in scan.Ids) Assert.Equal("26.10.1", Assert.Single(scan.Items(id, "dependencies")).GetProperty("version").GetString());
    }

    [Fact]
    public async Task OneBrokenArchiveCostsOnlyItsOwnRow()
    {
        string good = _fixture.Package("Good", "net8.0", Dependency, ("content/project.json", ScanFixture.Manifest()));
        File.WriteAllText(Path.Combine(Feed, "Broken.1.0.0.nupkg"), "no archive");
        File.WriteAllText(Path.Combine(Feed, "notes.txt"), "no package");
        _fixture.Package("Odd", "net8.0", Dependency, ("content/project.json", ScanFixture.Manifest()), ("content/../../evil.json", "{}"), ("content/a.json", "{}"), ("content/a.json", "{}"));
        var scan = await _fixture.ScanAsync(3, "--feed", Feed);
        Assert.Equal(["feed/Broken.1.0.0.nupkg", "feed/Good.1.2.0.nupkg", "feed/Odd.1.2.0.nupkg"], scan.Ids);
        Assert.Equal([": The archive cannot be read."], Scan.Texts(scan.Process("feed/Broken.1.0.0.nupkg")));
        Assert.Equal("unknown", scan.Fact("feed/Broken.1.0.0.nupkg", "compatibility"));
        Assert.Contains(": The package has a file with an invalid or repeated name. It was not read.", Scan.Texts(scan.Process("feed/Odd.1.2.0.nupkg")));
        Assert.Equal("windows", scan.Fact("feed/Good.1.2.0.nupkg", "compatibility"));

        // One package is an input too.
        Assert.Equal(["Good.1.2.0.nupkg"], (await _fixture.ScanAsync(0, good)).Ids);
    }

    [Fact]
    public async Task ReadsTheNewestVersionsOfAFeedOnAServer()
    {
        _fixture.Package("Orders", "net8.0", Dependency, ("content/project.json", ScanFixture.Manifest()));
        _fixture.Package("Invoices", "net8.0", Dependency, ("content/project.json", ScanFixture.Manifest()));
        _fixture.Package("Library", "net8.0", "", ("lib/net8.0/Library.dll", ""));
        using var server = new FeedServer(Feed) { Broken = "Invoices" };
        string configuration = Path.Combine(_fixture.Root, "nuget.config");
        File.WriteAllText(configuration, $"""<configuration><packageSources><clear /><add key="estate" value="{server.Index}" allowInsecureConnections="true" /></packageSources></configuration>""");
        var scan = await _fixture.ScanAsync(3, "--feed", "estate", "--configfile", configuration);
        Assert.Equal(["estate/Invoices.1.2.0.nupkg", "estate/Orders.1.2.0.nupkg"], scan.Ids);
        Assert.Single(Scan.Texts(scan.Process("estate/Invoices.1.2.0.nupkg")));
        Assert.Equal("windows", scan.Fact("estate/Orders.1.2.0.nupkg", "compatibility"));
        Assert.DoesNotContain("localhost:", scan.Json.Replace("\"host\"", "", StringComparison.Ordinal), StringComparison.Ordinal);

        var (code, _, error) = await _fixture.RunAsync("--feed", "nowhere", "--configfile", configuration);
        Assert.Equal((2, "The feed is no folder and no enabled source in the NuGet configuration.\n"), (code, error));
    }

    // Studio writes the kind of the project. Without it, only the folder in the archive says that a package has its source files.
    [Theory]
    [InlineData("content/", "Legacy", "included")]
    [InlineData("", "Legacy", "included")]
    [InlineData("content/", "Windows", "none")]
    public async Task ALegacyPackageWithoutItsWorkflowsIsNotCompiled(string folder, string target, string sources)
    {
        _fixture.Package("Orders", ".NETFramework4.6.1", Dependency, (folder + "project.json", ScanFixture.Manifest(target, dotNet: null)));
        bool included = sources == "included";
        var scan = await _fixture.ScanAsync(included ? 3 : 0, "--feed", Feed);
        const string id = "feed/Orders.1.2.0.nupkg";
        Assert.Equal(sources, scan.Process(id).GetProperty("sources").GetString());
        Assert.Equal(included ? "unknown: missing" : "unavailable", scan.Fact(id, "superInitializeFirst"));
        Assert.Equal(included ? "[]" : "unavailable", scan.Fact(id, "secrets/workflows"));
        Assert.Equal(included ? ["Main.xaml: The entry point does not exist."] : [], Scan.Texts(scan.Process(id)));
    }

    // Nobody knows which of the two the Robot uses.
    [Fact]
    public async Task ARepeatedSettingsFileIsNoKnownSetting()
    {
        const string file = "content/.settings/Release/settings-0123456789abcdef.json";
        _fixture.Package("Orders", "net8.0", Dependency, ("content/project.json", ScanFixture.Manifest()),
            (file, """{ "Super.Extensions.FailureThreshold": "5" }"""), (file, """{ "Super.Extensions.FailureThreshold": "1" }"""));
        Assert.Equal("unknown", (await _fixture.ScanAsync(3, "--feed", Feed)).Fact("feed/Orders.1.2.0.nupkg", "superSettings"));
    }

    // An audit stops at 1000 packages. An estate has more, because libraries count too.
    [Theory]
    [InlineData(1200, 10_000, false)]
    [InlineData(1200, 300, true)] // Such as a server that refuses to skip more results.
    [InlineData(1200, 300, true, HttpStatusCode.NotFound)]
    [InlineData(1200, 300, true, HttpStatusCode.OK)] // Without a list.
    public async Task ReadsALargeFeedOnAServer(int packages, int refused, bool more, HttpStatusCode refusal = HttpStatusCode.BadRequest)
    {
        using var large = new ScanFixture { Server = new Listing(packages, refused, refusal) };
        string configuration = Path.Combine(large.Root, "nuget.config");
        File.WriteAllText(configuration, """<configuration><packageSources><clear /><add key="estate" value="https://feed.contoso.com/index.json" /></packageSources></configuration>""");
        var scan = await large.ScanAsync(3, "--feed", "estate", "--configfile", configuration);
        Assert.Equal(more ? refused : packages, scan.Ids.Length);
        Assert.Equal(more ? [$"estate: The feed has more packages than the {refused} that it listed. The rest was not read."] : [], scan.Problems);
    }

    // Without one page there is nothing to report.
    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.OK)]
    public async Task AFeedThatListsNothingIsAFailure(HttpStatusCode refusal)
    {
        using var empty = new ScanFixture { Server = new Listing(1200, 0, refusal) };
        string configuration = Path.Combine(empty.Root, "nuget.config");
        File.WriteAllText(configuration, """<configuration><packageSources><clear /><add key="estate" value="https://feed.contoso.com/index.json" /></packageSources></configuration>""");
        Assert.Equal((2, "", "feed.contoso.com gave an unexpected answer.\n"), await empty.RunAsync("--feed", "estate", "--configfile", configuration));
    }

    // Lists packages and delivers none.
    private sealed class Listing(int packages, int refused, HttpStatusCode refusal) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/index.json") return Answer(new Dictionary<string, object>
            {
                ["resources"] = new[] { ("PackageBaseAddress/3.0.0", "flat"), ("SearchQueryService", "search") }
                    .Select(item => new Dictionary<string, string> { ["@type"] = item.Item1, ["@id"] = "https://feed.contoso.com/" + item.Item2 })
            });
            if (path != "/search") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            int skip = int.Parse(Regex.Match(request.RequestUri.Query, "skip=([0-9]+)").Groups[1].Value);
            return skip >= refused ? Task.FromResult(new HttpResponseMessage(refusal) { Content = new StringContent("{}") })
                : Answer(new { totalHits = packages, data = Enumerable.Range(skip, Math.Clamp(packages - skip, 0, 100)).Select(i => new { id = $"Process{i}", version = "1.0.0" }) });
        }

        private static Task<HttpResponseMessage> Answer(object content) => Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(content)) });
    }
}
