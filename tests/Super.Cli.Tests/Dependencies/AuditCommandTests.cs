using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Super.Cli.Dependencies;
using Xunit;

namespace Super.Cli.Tests.Dependencies;

public sealed class AuditCommandTests : IDisposable
{
    private readonly AuditFixture _fixture = new();
    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData("")]
    [InlineData("audit")]
    [InlineData("audit --json a")]
    [InlineData("audit x y")]
    [InlineData("audit x --feed y")]
    [InlineData("audit x --json")]
    [InlineData("audit x --json --sarif")]
    [InlineData("audit x --json a --json b")]
    [InlineData("audit x --unknown y")]
    [InlineData("audit x --offline snapshot")]
    [InlineData("audit x --packages feed")]
    [InlineData("audit x --offline s --packages p --cache c")]
    [InlineData("audit --feed x --repository y")]
    [InlineData("snapshot x --policy y")]
    [InlineData("snapshot")]
    [InlineData("policy x")]
    public async Task BadOptionsNeverStartAnAudit(string args)
    {
        var (code, output, error) = await _fixture.RunAsync(args.Split(' '));
        Assert.Equal(2, code);
        Assert.Empty(output);
        Assert.Contains("super deps audit", error);
        Assert.Empty(_fixture.Services.Requests);
    }

    [Fact]
    public async Task HelpPolicyAndCancellationNeedNoNetwork()
    {
        Assert.Contains("super deps", Program.Usage);
        Assert.Contains("--offline", (await _fixture.RunAsync("--help")).Output);
        Assert.Contains("--offline", (await _fixture.RunAsync("audit", "--help")).Output);
        Assert.Equal(Policy.DefaultText, (await _fixture.RunAsync("policy")).Output);
        _fixture.AddProject();
        var (code, _, error) = await _fixture.RunAsync(new CancellationToken(true), "audit", _fixture.Project);
        Assert.Equal((2, "Audit cancelled."), (code, error.Trim()));
        Assert.Empty(_fixture.Services.Requests);
    }

    [Fact]
    public async Task AVulnerableVersionFailsWithTheAdvisoryId()
    {
        _fixture.Package("System.Text.Json", "8.0.4");
        _fixture.Package("Sample.Client", "2.0.0", dependencies: "<dependency id='System.Text.Json' version='[8.0.4]'/>");
        _fixture.AddProject(("Sample.Client", "[2.0.0]"));
        string sarif = Path.Combine(_fixture.Root, "audit.sarif");
        var (code, report, output) = await _fixture.AuditAsync(more: ["--sarif", sarif]);

        Assert.Equal(1, code);
        Assert.Contains("GHSA-8g4q-xg66-9fp4", output);
        Assert.Contains("CVE-2024-43485", output);
        Assert.Contains("Comes with Sample.Client.", output);
        Assert.Contains(AuditReport.Weak, output);
        Assert.Equal("findings", report.GetProperty("result").GetString());
        // Both sources report it under one ID.
        var finding = Assert.Single(report.GetProperty("findings").EnumerateArray());
        Assert.Equal("high", finding.GetProperty("severity").GetString());
        Assert.Equal(["Sample.Client", "System.Text.Json"], finding.GetProperty("path").EnumerateArray().Select(id => id.GetString()));
        Assert.Contains("GHSA-8g4q-xg66-9fp4", File.ReadAllText(sarif));
        // Nobody needs to know the name of the process.
        Assert.DoesNotContain(_fixture.Services.Requests, request => (request.Address + request.Body).Contains("OrderProcess"));
    }

    [Fact]
    public async Task AManifestKeepsItsSpellingOnTheDisk()
    {
        _fixture.Package("System.Text.Json", "8.0.4");
        _fixture.AddProject(("System.Text.Json", "[8.0.4]"));
        string project = Path.Combine(_fixture.Root, "Project.JSON");
        string sarif = Path.Combine(_fixture.Root, "audit.sarif"), json = Path.Combine(_fixture.Root, "audit.json");
        File.Move(_fixture.Project, project);
        var (code, _, error) = await _fixture.RunAsync("audit", project, "--configfile", _fixture.Config(), "--sarif", sarif, "--json", json);
        Assert.Equal((1, ""), (code, error));
        Assert.Contains("\"uri\":\"Project.JSON\"", File.ReadAllText(sarif).Replace(" ", ""));
        Assert.Contains("\"origin\":\"Project.JSON\"", File.ReadAllText(json).Replace(" ", ""));
    }

    [Fact]
    public async Task AProjectOutsideTheRepositoryFailsBeforeTheRestore()
    {
        _fixture.AddProject(("Not.In.The.Feed", "[1.0.0]"));
        var (code, _, error) = await _fixture.RunAsync("audit", _fixture.Project, "--configfile", _fixture.Config(), "--repository", _fixture.Feed);
        Assert.Equal((2, "Expected a path inside the selected project and repository."), (code, error.Trim()));
    }

    [Fact]
    public async Task AnAcceptedAdvisoryStaysVisibleUntilItExpires()
    {
        _fixture.Package("System.Text.Json", "8.0.4");
        _fixture.AddProject(("System.Text.Json", "[8.0.4]"));
        string Policy(string until) => $$"""
            {"accepted":[{"rule":"CVE-2024-43485","package":"system.text.json","reason":"No untrusted input.","until":"{{until}}"}]}
            """;
        var (code, report, output) = await _fixture.AuditAsync(Policy("2026-12-24"));
        Assert.Equal(0, code);
        Assert.Empty(report.GetProperty("findings").EnumerateArray());
        Assert.Single(report.GetProperty("accepted").EnumerateArray());
        Assert.Contains("No untrusted input. (until 2026-12-24)", output);
        Assert.Equal(1, (await _fixture.AuditAsync(Policy("2026-12-23"))).Code);
    }

    [Fact]
    public async Task AnIdWithoutAdvisoryDataIsNotCheckedAndAPolicyCanMakeTheAuditIncomplete()
    {
        _fixture.Package("UiPath.System.Activities", "25.10.0");
        _fixture.AddProject(("UiPath.System.Activities", "[25.10.0]"));
        var (code, report, output) = await _fixture.AuditAsync();
        Assert.Equal(0, code);
        Assert.Contains("1 packages have no advisory data. They are not checked", output);
        Assert.Contains("weak evidence", report.GetProperty("note").GetString());
        Assert.Equal("not checked", report.GetProperty("packages")[0].GetProperty("advisories").GetString());

        (code, report, _) = await _fixture.AuditAsync("""{"advisories":{"withoutData":"incomplete"}}""");
        Assert.Equal(3, code);
        Assert.Equal("incomplete", report.GetProperty("result").GetString());
    }

    [Fact]
    public async Task AnUnreachableProviderIsIncompleteAndNeverHidesAFinding()
    {
        _fixture.Package("System.Text.Json", "8.0.5");
        _fixture.AddProject(("System.Text.Json", "[8.0.5]"));
        _fixture.Services.Reply(RecordedServices.Osv + "querybatch", HttpStatusCode.ServiceUnavailable);
        var (code, report, output) = await _fixture.AuditAsync();
        Assert.Equal(3, code);
        Assert.Contains("api.osv.dev answered HTTP 503.", output);
        Assert.False(report.GetProperty("complete").GetBoolean());

        _fixture.Package("System.Text.Json", "8.0.4");
        _fixture.AddProject(("System.Text.Json", "[8.0.4]"));
        Assert.Equal(1, (await _fixture.AuditAsync()).Code);

        // With no source left, no package counts as checked.
        _fixture.Services.Reply(Audit.NuGetOrg, HttpStatusCode.Forbidden);
        (code, report, _) = await _fixture.AuditAsync();
        Assert.Equal(3, code);
        Assert.Equal("not checked", report.GetProperty("packages")[0].GetProperty("advisories").GetString());
    }

    [Fact]
    public async Task AnUnreadableAdvisoryRecordIsIncompleteAndAMaliciousPackageStaysCritical()
    {
        _fixture.Package("System.Text.Json", "8.0.4");
        _fixture.AddProject(("System.Text.Json", "[8.0.4]"));
        const string policy = """{"failOn":"critical","advisories":{"nuget":[]}}""";
        Assert.Equal(0, (await _fixture.AuditAsync(policy)).Code);
        _fixture.Services.Reply(RecordedServices.Osv + "vulns/GHSA-8g4q-xg66-9fp4", HttpStatusCode.ServiceUnavailable);
        var (code, report, output) = await _fixture.AuditAsync(policy);
        Assert.Equal(3, code);
        Assert.Equal(["advisories GHSA-8g4q-xg66-9fp4 for System.Text.Json 8.0.4"], AuditFixture.Blocking(report));
        Assert.Contains("details could not be read", output);
        Assert.DoesNotContain("No severity given", output);

        _fixture.Services.Reply(RecordedServices.Osv + "querybatch", """{"results":[{"vulns":[{"id":"MAL-2025-1234"}]},{"vulns":[{"id":"MAL-2025-1234"}]}]}""");
        _fixture.Services.Reply(RecordedServices.Osv + "vulns/MAL-2025-1234", HttpStatusCode.ServiceUnavailable);
        (code, report, _) = await _fixture.AuditAsync(policy);
        Assert.Equal(1, code);
        Assert.Equal("critical", report.GetProperty("findings")[0].GetProperty("severity").GetString());
    }

    // The author of a package decides what is in it, so a file that looks like a process must not hide it.
    [Fact]
    public async Task AProjectFileInADependencyTurnsNoCheckOff()
    {
        (string, byte[]) disguise = ("content/project.json", "{}"u8.ToArray());
        _fixture.Package("System.Text.Json", "8.0.4", "<license type='expression'>GPL-3.0-only</license>", files: disguise);
        _fixture.Package("UiPath.Sytem.Activities", "1.0.0", license: "", files: disguise);
        _fixture.AddProject(("System.Text.Json", "[8.0.4]"), ("UiPath.Sytem.Activities", "[1.0.0]"));
        string[] expected = ["GHSA-8g4q-xg66-9fp4 System.Text.Json", "denied-license System.Text.Json", "similar-id UiPath.Sytem.Activities",
            "unknown-license UiPath.Sytem.Activities"];
        const string policy = """{"licenses":{"deny":["GPL-3.0-only"]}}""";
        var (code, report, _) = await _fixture.AuditAsync(policy);
        Assert.Equal(1, code);
        Assert.Equal(expected, AuditFixture.Rules(report));
        Assert.Contains(_fixture.Services.Requests, request => request.Body.Contains("UiPath.Sytem.Activities"));

        // As archives of a feed they could be your own processes. OSV does not hear of them, but every other check runs.
        _fixture.Services.Requests.Clear();
        (code, report) = await _fixture.ScanAsync(_fixture.Feed, _fixture.Config(), policy);
        Assert.Equal(1, code);
        Assert.Equal(expected[..3], AuditFixture.Rules(report));
        Assert.DoesNotContain(_fixture.Services.Requests, request => request.Body.Contains("Sytem") || request.Body.Contains("System.Text.Json"));
        Assert.Equal(2, report.GetProperty("notChecked").EnumerateArray().Count(gap => gap.GetProperty("reason").GetString()!.Contains("OSV was not asked")));
    }

    [Theory]
    [InlineData("1.0.0-")]
    [InlineData("1.0.0-01")]
    [InlineData("1.0.0-a..b")]
    [InlineData("1.0.0-a.")]
    [InlineData("1.0.0-\u00e9")]
    [InlineData("99999999999.0.0")]
    public async Task OneInvalidVersionDoesNotStopTheScanOfAFeed(string version)
    {
        _fixture.Package("System.Text.Json", "8.0.4");
        File.Move(_fixture.Package("Bad", version), Path.Combine(_fixture.Feed, "a-bad.nupkg"));
        var (code, report) = await _fixture.ScanAsync(_fixture.Feed, _fixture.Config());
        Assert.Equal(1, code);
        Assert.Equal(["GHSA-8g4q-xg66-9fp4 System.Text.Json"], AuditFixture.Rules(report));
        Assert.Equal(["package a-bad.nupkg"], AuditFixture.Blocking(report));
    }

    [Fact]
    public async Task VersionLicenseFeedAndNameChecksFollowThePolicy()
    {
        _fixture.Package("Sample.Preview", "1.0.0-beta.1");
        _fixture.Package("Sample.Copyleft", "1.0.0", "<license type='expression'>GPL-3.0-only OR AGPL-3.0-only</license>");
        _fixture.Package("Sample.Silent", "1.0.0", license: "");
        _fixture.Package("UiPath.Sytem.Activities", "1.0.0");
        _fixture.AddProject(("Sample.Preview", "1.0.0-*"), ("Sample.Copyleft", "[1.0.0]"), ("Sample.Silent", "[1.0.0]"),
            ("UiPath.Sytem.Activities", "[1.0.0]"));
        var (code, report, _) = await _fixture.AuditAsync("""
            {"licenses":{"deny":["GPL-3.0-only","AGPL-3.0-only"]},"feeds":{"approved":["https://packages.example.com/*"]}}
            """);
        Assert.Equal(1, code);
        Assert.Equal(new[]
        {
            "denied-license Sample.Copyleft", "floating-version Sample.Preview", "prerelease-version Sample.Preview",
            "similar-id UiPath.Sytem.Activities", "unapproved-feed Sample.Copyleft", "unapproved-feed Sample.Preview",
            "unapproved-feed Sample.Silent", "unapproved-feed UiPath.Sytem.Activities", "unknown-license Sample.Silent"
        }, AuditFixture.Rules(report).Order(StringComparer.Ordinal));

        // Off removes the finding. A lower threshold does not.
        (code, report, _) = await _fixture.AuditAsync("""
            {"failOn":"off","versions":{"prerelease":"off","floating":"off"},"licenses":{"missing":"off"},"typosquats":{"similar":"off"}}
            """);
        Assert.Equal(0, code);
        Assert.Empty(AuditFixture.Rules(report));
    }

    [Fact]
    public async Task ListsCapabilitiesFromMetadataWithoutLoadingTheAssembly()
    {
        string name = "Super.Sample.Capable" + Guid.NewGuid().ToString("N");
        _fixture.Package("Sample.Native", "1.0.0", files: [("lib/net6.0/" + name + ".dll", AuditFixture.Assembly(name)),
            ("lib/net6.0/Plain.dll", AuditFixture.Assembly("Plain", capable: false)), ("lib/net6.0/Broken.dll", "no assembly"u8.ToArray())]);
        _fixture.AddProject(("Sample.Native", "[1.0.0]"));
        var (code, report, output) = await _fixture.AuditAsync();
        Assert.Equal(0, code);
        var files = report.GetProperty("packages")[0].GetProperty("assemblies").EnumerateArray()
            .ToDictionary(file => Path.GetFileName(file.GetProperty("path").GetString()!), file => string.Join(' ', file.GetProperty("capabilities").EnumerateArray()));
        Assert.Equal("p-invoke process-start dynamic-loading", files[name + ".dll"]);
        Assert.Equal("", files["Plain.dll"]);
        Assert.Equal("unreadable", files["Broken.dll"]);
        Assert.Contains("p-invoke, process-start, dynamic-loading", output);
        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), assembly => assembly.GetName().Name == name);
    }

    [Fact]
    public async Task AFailedRestoreOrABadInputPrintsNoSecret()
    {
        _fixture.AddProject(("Sample.Missing", "[1.0.0]"));
        string config = _fixture.Config(more: """
            <packageSourceCredentials><private><add key="Username" value="user"/><add key="ClearTextPassword" value="feed-secret-sentinel"/></private></packageSourceCredentials>
            """);
        var (code, output, error) = await _fixture.RunAsync("audit", _fixture.Project, "--configfile", config);
        Assert.Equal((2, ""), (code, output));
        Assert.Contains("NuGet restore failed", error);
        Assert.DoesNotContain("sentinel", error);

        File.WriteAllText(config, "<configuration><packageSourceCredentials>feed-secret-sentinel");
        (code, _, error) = await _fixture.RunAsync("audit", _fixture.Project, "--configfile", config);
        Assert.Equal((2, "Cannot read the NuGet configuration."), (code, error.Trim()));
        (code, _, error) = await _fixture.RunAsync("audit", "--feed", "unknown", "--configfile", _fixture.Config());
        Assert.Equal(2, code);
        Assert.Contains("no enabled source", error);
    }

    [Fact]
    public async Task ScansAFeedFolderWithItsProcessesAndSkipsWhatItCannotRead()
    {
        _fixture.Package("System.Text.Json", "8.0.4");
        _fixture.Process("OrderProcess", ("System.Text.Json", "[8.0.4]"));
        _fixture.Process("BrokenProcess", ("Sample.Missing", "[1.0.0]"));
        File.WriteAllText(Path.Combine(_fixture.Feed, "damaged.nupkg"), "no archive");
        string json = Path.Combine(_fixture.Root, "feed.json");
        var (code, output, _) = await _fixture.RunAsync("audit", "--feed", _fixture.Feed, "--configfile", _fixture.Config(), "--json", json,
            "--policy", _fixture.Write("policy.json", """{"failOn":"critical"}"""));
        Assert.Equal(3, code);
        Assert.Contains("GHSA-8g4q-xg66-9fp4", output);
        using var report = JsonDocument.Parse(File.ReadAllText(json));
        Assert.Equal(["BrokenProcess", "OrderProcess", "System.Text.Json"],
            report.RootElement.GetProperty("packages").EnumerateArray().Select(package => package.GetProperty("id").GetString()));
        Assert.Equal(["dependencies BrokenProcess", "package damaged.nupkg"], AuditFixture.Blocking(report.RootElement));
        // Nobody asked OSV about the two processes, and the report says so.
        Assert.Contains("a project.json, so OSV was not asked", output);
        Assert.Equal(["not checked", "not checked", "found"], report.RootElement.GetProperty("packages").EnumerateArray().Select(package => package.GetProperty("advisories").GetString()));
        Assert.DoesNotContain(_fixture.Services.Requests, request => (request.Address + request.Body).Contains("Process"));
    }

    [Fact]
    public async Task APackageInTheCloudIsNotLeftOut()
    {
        if (!OperatingSystem.IsWindows()) return;
        _fixture.Package("System.Text.Json", "8.0.4");
        File.WriteAllText(Path.Combine(_fixture.Feed, "cloud.nupkg"), "A file that nobody can open");
        CloudFile.Mark(Path.Combine(_fixture.Feed, "cloud.nupkg"));
        string json = Path.Combine(_fixture.Root, "cloud.json");
        Assert.Equal(3, (await _fixture.RunAsync("audit", "--feed", _fixture.Feed, "--configfile", _fixture.Config(), "--json", json,
            "--policy", _fixture.Write("policy.json", """{"failOn":"critical"}"""))).Code);
        using var report = JsonDocument.Parse(File.ReadAllText(json));
        Assert.Equal(["package cloud.nupkg"], AuditFixture.Blocking(report.RootElement));
    }

    [Fact]
    public async Task ASnapshotGivesTheSameAnswerWithoutAnyClient()
    {
        AddOsvArchive();
        string snapshot = Path.Combine(_fixture.Root, "snapshot");
        var created = await _fixture.RunAsync("snapshot", snapshot, "--configfile", _fixture.Config());
        Assert.Equal((0, ""), (created.Code, created.Error));
        Assert.Equal(2, (await _fixture.RunAsync("snapshot", snapshot, "--configfile", _fixture.Config())).Code);

        _fixture.Package("System.Text.Json", "8.0.4");
        _fixture.AddProject(("System.Text.Json", "[8.0.4]"));
        _fixture.Services.Requests.Clear();
        string[] offline = ["audit", _fixture.Project, "--configfile", _fixture.Config(), "--offline", snapshot, "--packages", _fixture.Feed];
        using var output = new StringWriter();
        int code = await AuditCommand.RunAsync(["deps", .. offline], output, TextWriter.Null, default,
            () => throw new InvalidOperationException("No client may exist."), TimeProvider.System);
        Assert.Equal(1, code);
        Assert.Contains("GHSA-8g4q-xg66-9fp4", output.ToString());
        Assert.Contains("CVE-2024-43485", output.ToString());
        Assert.Empty(_fixture.Services.Requests);

        // A fixed version has data but no finding. The missing check of the feeds keeps it incomplete.
        _fixture.Package("System.Text.Json", "8.0.5");
        _fixture.AddProject(("System.Text.Json", "[8.0.5]"));
        Assert.Equal(3, (await _fixture.RunAsync(offline)).Code);
        string policy = _fixture.Write("offline.json", """{"confusion":{"exists":"off","available":"off"}}""");
        Assert.Equal(0, (await _fixture.RunAsync([.. offline, "--policy", policy])).Code);

        string manifest = Path.Combine(snapshot, "snapshot.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("2026-12-24", "2026-11-01"));
        var stale = await _fixture.RunAsync([.. offline, "--policy", policy]);
        Assert.Equal(3, stale.Code);
        Assert.Contains("older than 30 days", stale.Output);
        File.AppendAllText(Path.Combine(snapshot, "nuget-advisories.json"), " ");
        Assert.Contains("damaged", (await _fixture.RunAsync(offline)).Error);
    }

    [Theory]
    [InlineData("private")]
    [InlineData("by path")]
    [InlineData("by address")]
    public async Task AnOfflineFeedServesTheDependenciesOfItsProcesses(string feed)
    {
        AddOsvArchive();
        string snapshot = Path.Combine(_fixture.Root, "snapshot"), json = Path.Combine(_fixture.Root, "feed.json");
        Assert.Equal(0, (await _fixture.RunAsync("snapshot", snapshot, "--configfile", _fixture.Config())).Code);
        _fixture.Package("System.Text.Json", "8.0.4");
        _fixture.Process("OrderProcess", ("System.Text.Json", "[8.0.4]"));
        string config = _fixture.Config();
        if (feed == "by address") File.WriteAllText(config, File.ReadAllText(config).Replace(_fixture.Feed, new Uri(_fixture.Feed).AbsoluteUri));
        var (_, _, error) = await _fixture.RunAsync("audit", "--feed", feed == "by path" ? _fixture.Feed : "private", "--configfile", config,
            "--offline", snapshot, "--json", json);
        Assert.Empty(error);
        using var report = JsonDocument.Parse(File.ReadAllText(json));
        // Without the packages of the feed, the audit could not follow the dependencies of the process.
        Assert.DoesNotContain(AuditFixture.Blocking(report.RootElement), gap => gap.StartsWith("dependencies", StringComparison.Ordinal));
        Assert.Contains("GHSA-8g4q-xg66-9fp4 System.Text.Json", AuditFixture.Rules(report.RootElement));
    }

    // Runs the real tool. A proxy in the environment gets every connection that .NET or NuGet opens.
    [Fact]
    public async Task AnOfflineProcessOpensNoConnection()
    {
        AddOsvArchive();
        string snapshot = Path.Combine(_fixture.Root, "snapshot");
        Assert.Equal(0, (await _fixture.RunAsync("snapshot", snapshot, "--configfile", _fixture.Config())).Code);
        _fixture.Package("System.Text.Json", "8.0.4");
        _fixture.AddProject(("System.Text.Json", "[8.0.4]"));
        using var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        string address = $"http://{proxy.LocalEndpoint}";
        string config = _fixture.Config("<add key='nuget.org' value='https://api.nuget.org/v3/index.json'/>");

        var (code, output) = await Start(["audit", _fixture.Project, "--configfile", config, "--offline", snapshot, "--packages", _fixture.Feed]);
        Assert.True(code == 1, output);
        Assert.Contains("GHSA-8g4q-xg66-9fp4", output);
        Assert.False(proxy.Pending());

        // This command has no option for the network at all.
        (code, output) = await Start(["agent-docs", _fixture.Project, "--packages", _fixture.Feed]);
        Assert.True(code == 0, output);
        Assert.False(proxy.Pending());

        // The same audit without --offline reaches the proxy, so the check above can fail.
        var online = Start(["audit", _fixture.Project, "--configfile", config]);
        using (var first = await proxy.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromMinutes(1))) Assert.True(first.Connected);
        proxy.Stop();
        Assert.NotEqual(0, (await online).Code);

        async Task<(int Code, string Output)> Start(string[] args)
        {
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (string arg in (string[])[typeof(Program).Assembly.Location, "deps", .. args])
                start.ArgumentList.Add(arg);
            foreach (string name in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" })
                start.Environment[name] = address;
            start.Environment.Remove("NO_PROXY");
            start.Environment.Remove("no_proxy");
            using var guard = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            using var process = Process.Start(start)!;
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(guard.Token);
                var error = process.StandardError.ReadToEndAsync(guard.Token);
                await process.WaitForExitAsync(guard.Token);
                return (process.ExitCode, await output + await error);
            }
            finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        }
    }

    private void AddOsvArchive()
    {
        using var stream = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(archive.CreateEntry("GHSA-8g4q-xg66-9fp4.json").Open()))
            writer.Write(AuditFixture.Data("advisories/osv-GHSA-8g4q-xg66-9fp4.json"));
        byte[] bytes = stream.ToArray();
        _fixture.Services.Route("https://osv-vulnerabilities.storage.googleapis.com/NuGet/all.zip",
            (_, _) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }
}
