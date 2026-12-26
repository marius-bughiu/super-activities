using System.Text;
using Super.Cli.Tests.Review;
using Super.Governance.Activities.Tests;
using Xunit;

namespace Super.Cli.Tests.Scan;

public sealed class ProjectFactsTests : IDisposable
{
    private readonly ScanFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task TellsTheThreeKindsOfProjectsApart()
    {
        _fixture.Project("Legacy", ScanFixture.Manifest("Legacy", dotNet: null, studio: "22.10.3.0"));
        _fixture.Project("Old", ScanFixture.Manifest(target: null, dotNet: null, studio: "20.10.6.0"));
        _fixture.Project("Windows6", ScanFixture.Manifest(dotNet: "net6.0"));
        _fixture.Project("Windows8", ScanFixture.Manifest(dotNet: "net8.0"));
        _fixture.Project("Portable10", ScanFixture.Manifest("Portable", "net10.0"));
        var scan = await _fixture.ScanAsync(0, _fixture.Estate);

        string[] Row(string id) => [scan.Fact(id, "compatibility"), scan.Fact(id, "dotNet"), scan.Fact(id, "minimumRobotVersion")];
        Assert.Equal(["windows-legacy", "net461", "absent"], Row("estate/Legacy"));
        Assert.Equal(["windows-legacy", "net461", "absent"], Row("estate/Old"));
        Assert.Equal(["windows", "net6.0", "22.4"], Row("estate/Windows6"));
        Assert.Equal(["windows", "net8.0", "24.10"], Row("estate/Windows8"));
        Assert.Equal(["cross-platform", "net10.0", "26.10"], Row("estate/Portable10"));
        Assert.Equal(["Orders", "1.2.0", "Process", "26.10.1.0", "VisualBasic", "project"], [scan.Fact("estate/Windows8", "name"), scan.Fact("estate/Windows8", "version"),
            scan.Fact("estate/Windows8", "type"), scan.Fact("estate/Windows8", "studioVersion"), scan.Fact("estate/Windows8", "expressionLanguage"),
            scan.Process("estate/Windows8").GetProperty("sources").GetString()!]);
        Assert.Equal(["estate/Legacy", "estate/Old", "estate/Portable10", "estate/Windows6", "estate/Windows8"], scan.Ids);
        Assert.StartsWith("Processes: 5. 1 cross-platform, 2 windows, 2 windows-legacy\n", scan.Output, StringComparison.Ordinal);
    }

    // Studio 21.10 brought the other two kinds. A later project without the property is no known kind.
    [Theory]
    [InlineData(null, "21.4.4.0", null, "windows-legacy", "net461", "absent")]
    [InlineData(null, "21.10.3.0", null, "unknown", "unknown", "unknown")]
    [InlineData(null, null, null, "unknown", "unknown", "unknown")]
    [InlineData(null, "latest", null, "unknown", "unknown", "unknown")]
    [InlineData("Mobile", "27.4.0.0", null, "unknown: Mobile", "unknown", "unknown")]
    [InlineData("Windows", "24.10.1.0", null, "windows", "unknown", "unknown")]
    [InlineData("Windows", "26.10.1.0", "net9.0", "windows", "net9.0", "unknown: net9.0")]
    [InlineData("Windows", "26.10.1.0", "newest", "windows", "unknown: newest", "unknown: newest")]
    public async Task ShowsWhatItCannotTellAsUnknown(string? target, string? studio, string? dotNet, string compatibility, string framework, string robot)
    {
        _fixture.Project("P", ScanFixture.Manifest(target, dotNet, studio));
        var scan = await _fixture.ScanAsync(0, _fixture.Estate);
        Assert.Equal([compatibility, framework, robot], [scan.Fact("estate/P", "compatibility"), scan.Fact("estate/P", "dotNet"), scan.Fact("estate/P", "minimumRobotVersion")]);
    }

    [Fact]
    public async Task ShowsTheUndocumentedRobotVersionOnlyAsAHint()
    {
        _fixture.Project("P", ScanFixture.Manifest(dotNet: null, more: """ "runtimeOptions": { "robotVersion": "24.10.0" }, """));
        var scan = await _fixture.ScanAsync(0, _fixture.Estate);
        Assert.Equal("unknown: runtimeOptions.robotVersion 24.10.0", scan.Fact("estate/P", "minimumRobotVersion"));
        Assert.Contains("\"(unknown: runtimeOptions.robotVersion 24.10.0)\"", scan.Csv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportsSuperCoverage()
    {
        const string packages = "\"M.Super.Extensions\": \"[2.0.0]\", \"UiPath.System.Activities\": \"[26.10.1]\", \"M.Super.AppInsights.Activities\": \"[2.0.0, 3.0.0)\"";
        _fixture.Project("Covered", ScanFixture.Manifest(dependencies: packages), initialized: true);
        _fixture.Project("Without");
        _fixture.Project("Library", ScanFixture.Manifest(type: "Library"));
        _fixture.Write("Coded/project.json", ScanFixture.Manifest(main: "Main.cs"));
        _fixture.Write("Coded/Main.cs", "public class Main { }");
        _fixture.Write("Missing/project.json", ScanFixture.Manifest());
        var scan = await _fixture.ScanAsync(3, _fixture.Estate);

        Assert.Equal(["M.Super.AppInsights.Activities [2.0.0, 3.0.0)", "M.Super.Extensions 2.0.0"],
            scan.Items("estate/Covered", "superPackages").Select(item => $"{item.GetProperty("id")} {item.GetProperty("version")}"));
        Assert.Equal(["True", "False", "absent", "unknown: coded", "unknown: missing"],
            new[] { "Covered", "Without", "Library", "Coded", "Missing" }.Select(name => scan.Fact("estate/" + name, "superInitializeFirst")));
        Assert.Equal(["first", "notFirst", "coded", "missing"], new[] { "Covered", "Without", "Coded", "Missing" }
            .Select(name => Assert.Single(scan.Items("estate/" + name, "entryPoints")).GetProperty("superInitialize").GetString()));
        Assert.Equal("absent", scan.Fact("estate/Library", "entryPoints"));
        Assert.Equal(["Main.xaml: The entry point does not exist."], Scan.Texts(scan.Process("estate/Missing")));
        Assert.Contains("Super Initialize is not first: 1\n", scan.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FindsAnEntryPointInAnotherCase()
    {
        _fixture.Write("P/project.json", ScanFixture.Manifest(main: "main.xaml"));
        _fixture.Write("P/Main.xaml", ScanFixture.Workflow("", initialized: true));
        Assert.Equal("True", (await _fixture.ScanAsync(0, _fixture.Estate)).Fact("estate/P", "superInitializeFirst"));
    }

    [Fact]
    public async Task CountsOtherProjectFilesAndKeepsNestedProjectsApart()
    {
        _fixture.Project("P");
        _fixture.Write("P/Tests/project.json", ScanFixture.Manifest(type: "Tests"));
        _fixture.Write("P/Tests/Main.xaml", ScanFixture.Workflow("<ui:HttpClient EndPoint=\"https://tests.contoso.com\" />"));
        _fixture.Write("Web/project.json", """{ "name": "web", "targets": { "build": {} } }""");
        _fixture.Write("P/.local/project.json", ScanFixture.Manifest());
        var scan = await _fixture.ScanAsync(0, _fixture.Estate);
        Assert.Equal(["estate/P", "estate/P/Tests"], scan.Ids);
        Assert.Equal(1, scan.Report.GetProperty("otherProjects").GetInt32());
        Assert.Empty(scan.Hosts("estate/P", "workflows"));
        Assert.Equal(["https://tests.contoso.com 1"], scan.Hosts("estate/P/Tests", "workflows"));
    }

    // A file for another tool must not take a folder out of the scan.
    [Fact]
    public async Task ReadsAFolderWithAProjectFileOfAnotherTool()
    {
        _fixture.Project("P", ScanFixture.Manifest(main: "Web/Main.xaml"));
        _fixture.Write("P/Web/project.json", "{}");
        _fixture.Write("P/Web/Main.xaml", ScanFixture.Workflow("", initialized: true));
        _fixture.Write("P/Web/settings.json", $$"""{ "Password": "{{Synthetic.Get("password")}}" }""");
        _fixture.Write("P/Damaged/project.json", "{");
        _fixture.Write("P/Damaged/settings.json", $$"""{ "Password": "{{Synthetic.Get("password")}}" }""");
        ReviewFixture.GitIn(_fixture.Estate, "init", "--quiet");
        ReviewFixture.GitIn(_fixture.Estate, "add", "--all");
        ReviewFixture.GitIn(_fixture.Estate, "commit", "--quiet", "-m", "Projects");
        string list = Path.Combine(_fixture.Root, "list.txt");
        File.WriteAllText(list, "estate");
        foreach (string[] args in new string[][] { [_fixture.Estate], ["--repos", list] })
        {
            var scan = await _fixture.ScanAsync(1, args);
            Assert.Equal(["estate/P", "estate/P/Damaged"], scan.Ids);
            Assert.Equal(1, scan.Report.GetProperty("otherProjects").GetInt32());
            Assert.Equal("True", scan.Fact("estate/P", "superInitializeFirst"));
            Assert.Empty(Scan.Texts(scan.Process("estate/P")));
            Assert.Equal(["SUPER-SEC-002 Web/settings.json Password: password"], scan.Secrets("estate/P", "configuration"));
            Assert.Equal(["SUPER-SEC-002 settings.json Password: password"], scan.Secrets("estate/P/Damaged", "configuration"));
        }
    }

    // Each file is damaged in a way that another part of the reader notices.
    [Theory]
    [InlineData("project.json", "utf-16", "project.json: The file cannot be read.")]
    [InlineData("project.json", "{ \"name\": \"\\ud800\", \"studioVersion\": \"26.10\" }", "project.json: The file cannot be read.")]
    [InlineData("project.json", "{ \"studioVersion\": \"26.10\", \"entryPoints\": [ { \"filePath\": \"\\ud800.xaml\" } ] }", "project.json: The file cannot be read.")]
    [InlineData("project.json", "{ \"studioVersion\": \"26.10\", \"\\ud800\": 1, \"dependencies\": { \"\\ud800\": \"1.0.0\" } }", "project.json: ")]
    [InlineData(".settings/Debug/a.json", "{ \"Super.a\": \"\\ud800\" }", ".settings/Debug/a.json: The file cannot be read.")]
    [InlineData(".settings/Debug/a.json", "{ \"Super.\\ud800\": \"1\" }", ".settings/Debug/a.json: The file cannot be read.")]
    public async Task OneDamagedFileHidesNoSecretOfTheOthers(string file, string content, string problem)
    {
        _fixture.Project("P", content: $"<ui:HttpClient Password=\"{Synthetic.Get("password")}\" />");
        _fixture.Write("P/settings.json", $$"""{ "Password": "{{Synthetic.Get("password")}}" }""");
        _fixture.Write("P/" + file, content == "utf-16" ? Encoding.Unicode.GetBytes(ScanFixture.Manifest()) : Encoding.UTF8.GetBytes(content));
        var scan = await _fixture.ScanAsync(1, _fixture.Estate);
        Assert.Contains(Scan.Texts(scan.Process("estate/P")), text => text.StartsWith(problem, StringComparison.Ordinal));
        Assert.Equal(["SUPER-SEC-002 settings.json Password: password"], scan.Secrets("estate/P", "configuration"));
        Assert.Equal(["SUPER-SEC-001 Main.xaml line 8: password"], scan.Secrets("estate/P", "workflows"));
        Assert.False(scan.Process("estate/P").GetProperty("complete").GetBoolean());
    }

    [Fact]
    public async Task AFileOrFolderWithoutPermissionCostsOnlyItself()
    {
        _fixture.Project("Good");
        _fixture.Project("Manifest");
        _fixture.Write("Manifest/settings.json", $$"""{ "Password": "{{Synthetic.Get("password")}}" }""");
        _fixture.Write("Folder/Main.xaml", ScanFixture.Workflow(""));
        _fixture.Project("Folder/Below");
        _fixture.Project("Listed");
        _fixture.Write("Listed/Data/settings.json", "{}");
        _fixture.Project("Closed");
        if (!_fixture.Restrict(Path.Combine(_fixture.Estate, "Manifest", "project.json"), UnixFileMode.None)) return;
        _fixture.Restrict(Path.Combine(_fixture.Estate, "Folder"), UnixFileMode.UserRead);
        _fixture.Restrict(Path.Combine(_fixture.Estate, "Listed"), UnixFileMode.UserRead);
        _fixture.Restrict(Path.Combine(_fixture.Estate, "Closed"), UnixFileMode.None);
        var scan = await _fixture.ScanAsync(1, _fixture.Estate);
        Assert.Equal(["estate/Good", "estate/Listed", "estate/Manifest"], scan.Ids);
        Assert.True(scan.Process("estate/Good").GetProperty("complete").GetBoolean());
        Assert.Equal(["project.json: The file cannot be read."], Scan.Texts(scan.Process("estate/Manifest")));
        Assert.Single(scan.Secrets("estate/Manifest", "configuration"));
        Assert.NotEmpty(Scan.Texts(scan.Process("estate/Listed")));
        Assert.Equal(["estate/Closed: The folder cannot be read.", "estate/Folder/Below: The folder cannot be read.", "estate/Listed/Data: The folder cannot be read."],
            scan.Problems.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task OneBrokenProjectCostsOnlyItsOwnRow()
    {
        _fixture.Write("Broken/project.json", "{ \"name\": \"Orders\", ");
        _fixture.Write("Twice/project.json", """{ "name": "a", "name": "b", "studioVersion": "26.10" }""");
        _fixture.Write("List/project.json", "[]");
        _fixture.Write("Outside/project.json", ScanFixture.Manifest(main: "../Main.xaml"));
        _fixture.Write("Packages/project.json", ScanFixture.Manifest(dependencies: "\"a b\": 1"));
        _fixture.Write("Packages/Main.xaml", "<Activity");
        _fixture.Write("Packages/Config.xlsx", "no workbook");
        _fixture.Project("Good");
        var scan = await _fixture.ScanAsync(3, _fixture.Estate);

        Assert.False(scan.Report.GetProperty("complete").GetBoolean());
        Assert.Equal("windows", scan.Fact("estate/Good", "compatibility"));
        Assert.True(scan.Process("estate/Good").GetProperty("complete").GetBoolean());
        const string invalid = "project.json: The file is no valid JSON object without repeated names.";
        Assert.Equal([invalid], Scan.Texts(scan.Process("estate/Broken")));
        Assert.Equal([invalid], Scan.Texts(scan.Process("estate/Twice")));
        Assert.Equal("unknown", scan.Fact("estate/Broken", "compatibility"));
        Assert.Equal(["project.json: An entry point must be a relative XAML or C# path inside the project."], Scan.Texts(scan.Process("estate/Outside")));
        Assert.Equal(["Config.xlsx: The file cannot be read.", "Main.xaml: The file cannot be read.", "project.json: The dependencies cannot be read."],
            Scan.Texts(scan.Process("estate/Packages")));
        Assert.Equal("unknown", scan.Fact("estate/Packages", "dependencies"));
        Assert.Equal("unknown: unreadable", scan.Fact("estate/Packages", "superInitializeFirst"));
        Assert.Contains("estate/Broken/project.json: The file is no valid JSON", scan.Output, StringComparison.Ordinal);
        Assert.Contains("\"executionSuccessful\": false", scan.Sarif, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadsHostsWithoutTheRestOfTheAddress()
    {
        _fixture.Project("P", content: """
            <ui:HttpClient EndPoint="https://Orders.contoso.com:8443/api/customers/42?mail=jane@contoso.com" />
            <ui:HttpClient EndPoint="https://orders.contoso.com:8443/other" />
            <ui:HttpClient EndPoint="https://jane:4821/x@secret.contoso.com/path" />
            <ui:HttpClient EndPoint="ftp://jane:4821@files.contoso.com/path" />
            <ui:HttpClient EndPoint="[&quot;http://[::1]:5000/&quot; + id]" />
            <ui:HttpClient EndPoint="[&quot;https://&quot; + in_Host + &quot;/api&quot;]" />
            <ui:SendMail Server="smtp.contoso.com" Subject="mail.contoso.com" />
            <ui:DatabaseConnect ConnectionString="Server=tcp:db.contoso.com,1433;Database=orders;Integrated Security=true" />
            <ui:HttpClient EndPoint="http://h9.contoso.com:8080/users/john@corp.com" />
            <ui:Log Text="mongodb://jane:4821,x@d1.contoso.com:27017,D2.contoso.com/orders?replicaSet=a" />
            <ui:Log Text="https://list.contoso.com,Tulip.River" />
            <ui:Log Text="http://schemas.contoso.com/form and http://www.w3.org/2000/svg" />
            """);
        _fixture.Write("P/Data/Config.xlsx", ScanFixture.Workbook(["Name", "Value"], ["OrchestratorUrl", "https://cloud.uipath.com/contoso/default"]));
        _fixture.Write("P/Data/app.config", """<configuration xmlns="http://schemas.contoso.com/x"><add key="Erp" value="https://erp.contoso.com" /></configuration>""");
        _fixture.Write("P/Data/lists.json", """
            {
              "Origins": "https://a.contoso.com,https://b.contoso.com;https://c.contoso.com/x|http://d.contoso.com:81",
              "Paths": "https://a.contoso.com/one;https://a.contoso.com/two, https://e.contoso.com",
              "Jdbc": "jdbc:sqlserver://sql.contoso.com:1433;databaseName=Orders;user=jane"
            }
            """);
        var scan = await _fixture.ScanAsync(1, _fixture.Estate); // The password in the FTP address is a finding.
        // Nobody can tell whether the text in front of a port and an @ is a host or a user, so it only counts.
        Assert.Equal(["db.contoso.com:1433 1", "ftp://files.contoso.com 1", "http://(hidden) 1", "http://[::1]:5000 1", "https://(hidden) 1", "https://list.contoso.com 1",
            "https://orders.contoso.com:8443 2", "mongodb://d1.contoso.com:27017 1", "mongodb://d2.contoso.com 1", "smtp.contoso.com 1"], scan.Hosts("estate/P", "workflows"));
        Assert.Equal(["http://d.contoso.com:81 1", "https://a.contoso.com 3", "https://b.contoso.com 1", "https://c.contoso.com 1", "https://cloud.uipath.com 1", "https://e.contoso.com 1",
            "https://erp.contoso.com 1", "sqlserver://sql.contoso.com:1433 1"], scan.Hosts("estate/P", "configuration"));
        foreach (string text in new[] { scan.Json, scan.Csv, scan.Sarif, scan.Output })
            foreach (string hidden in new[] { "jane", "4821", "customers", "contoso/default", "h9", "john", "tulip" }) Assert.DoesNotContain(hidden, text, StringComparison.OrdinalIgnoreCase);
    }

    // The report counts hosts in small letters, but some keys are known by their capital ones.
    [Fact]
    public async Task AKeyIsNoHost()
    {
        string key = Synthetic.Get("aws");
        _fixture.Project("P", content: $"<ui:HttpClient EndPoint=\"https://{key}/orders\" /><ui:FtpScope Host=\"{key}\" />");
        var scan = await _fixture.ScanAsync(1, _fixture.Estate);
        Assert.Equal(["(hidden) 1", "https://(hidden) 1"], scan.Hosts("estate/P", "workflows"));
        Assert.DoesNotContain(key, scan.Json + scan.Csv + scan.Sarif + scan.Output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ReadsHostsWithoutADot()
    {
        _fixture.Project("P", content: """
            <ui:SendMail Server="localhost" /><ui:SendMail Server="MAIL01:25" /><ui:SendMail Server="[&quot;relay&quot;]" Subject="files" />
            <ui:FtpScope Host="ftp-01" /><ui:FtpScope Host="True" /><ui:FtpScope Host="21" /><ui:FtpScope Host="ask the team" />
            """);
        _fixture.Write("P/Data/settings.json", """{ "SmtpServer": "MAIL02", "UseServer": "false", "ProxyHost": "8080", "Folder": "archive" }""");
        var scan = await _fixture.ScanAsync(0, _fixture.Estate);
        Assert.Equal(["ftp-01 1", "localhost 1", "mail01:25 1", "relay 1"], scan.Hosts("estate/P", "workflows"));
        Assert.Equal(["mail02 1"], scan.Hosts("estate/P", "configuration"));
    }

    // Only a project without saved settings has the defaults for sure.
    [Fact]
    public async Task SettingsThatCannotBeReadAreUnknown()
    {
        const string good = """{ "Super.Extensions.FailureThreshold": "5" }""";
        foreach (string project in new[] { "Broken", "Closed", "None", "Partly" }) _fixture.Project(project);
        _fixture.Write("Broken/.settings/Debug/a.json", "{");
        _fixture.Write("Closed/.settings/Debug/a.json", good);
        _fixture.Write("Partly/.settings/Debug/a.json", good);
        _fixture.Write("Partly/.settings/Release/a.json", "[]");
        var scan = await _fixture.ScanAsync(3, _fixture.Estate);
        Assert.Equal(["unknown", "absent", "unknown"], new[] { "Broken", "None", "Partly" }.Select(name => scan.Fact("estate/" + name, "superSettings")));
        Assert.Equal([".settings/Release/a.json: The file cannot be read."], Scan.Texts(scan.Process("estate/Partly")));
        Assert.Single(scan.Items("estate/Closed", "superSettings"));

        if (OperatingSystem.IsWindows()) return; // Local policy may forbid link creation.
        Directory.CreateSymbolicLink(Path.Combine(_fixture.Estate, "None", ".settings"), Path.Combine(_fixture.Estate, "Closed", ".settings"));
        Assert.Equal("unknown", (await _fixture.ScanAsync(3, _fixture.Estate)).Fact("estate/None", "superSettings"));
        if (!_fixture.Restrict(Path.Combine(_fixture.Estate, "Closed", ".settings", "Debug"), UnixFileMode.None)) return;
        scan = await _fixture.ScanAsync(3, _fixture.Estate);
        Assert.Equal("unknown", scan.Fact("estate/Closed", "superSettings"));
        Assert.Equal([".settings/Debug: The folder cannot be read."], Scan.Texts(scan.Process("estate/Closed")));
    }

    [Fact]
    public async Task AnEntryPointInAClosedFolderIsNotMissing()
    {
        _fixture.Write("P/project.json", ScanFixture.Manifest(main: "Flows/Main.xaml"));
        _fixture.Write("P/Flows/Main.xaml", ScanFixture.Workflow("", initialized: true));
        if (!_fixture.Restrict(Path.Combine(_fixture.Estate, "P", "Flows"), UnixFileMode.None)) return;
        var scan = await _fixture.ScanAsync(3, _fixture.Estate);
        Assert.Equal("unknown: unreadable", scan.Fact("estate/P", "superInitializeFirst"));
        Assert.Equal(["Flows/Main.xaml: The entry point cannot be read.", "Flows: The folder cannot be read."], Scan.Texts(scan.Process("estate/P")).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ListsSuperSettingsAndHidesWhatCouldBePrivate()
    {
        _fixture.Project("P");
        _fixture.Write("P/.settings/Release/settings-0123456789abcdef.json", """
            {
              "Super.Extensions.FailureThreshold": "5", "Super.Extensions.CaptureOutputArguments": "True", "Super.Extensions.TraceIdFromJobKey": true,
              "Super.Extensions.AllowedExtensionTypes": "Contoso.Audit, Contoso.Metrics", "Super.OpenTelemetry.Endpoint": "https://otel.contoso.com:4318/v1/traces?team=orders",
              "Super.OpenTelemetry.Headers": "team=orders", "Super.Extensions.RedactionHmacKey": "Tulip", "Super.Orchestrator.PersonalAccessToken": "River",
              "Super.Future.Setting": "Basic", "Super.Future.Note": "ask jane@contoso.com", "Super.Future.Id": "a8Kx93LmQz71VbNc", "UiPath.System.Activities.Log": "Yes"
            }
            """);
        _fixture.Write("P/.settings/Debug/settings-0123456789abcdef.json", """{ "Super.Extensions.FailureThreshold": "1" }""");
        var scan = await _fixture.ScanAsync(0, _fixture.Estate);
        Assert.Equal([
            "Debug Super.Extensions.FailureThreshold=1",
            "Release Super.Extensions.AllowedExtensionTypes=Contoso.Audit, Contoso.Metrics",
            "Release Super.Extensions.CaptureOutputArguments=True",
            "Release Super.Extensions.FailureThreshold=5",
            "Release Super.Extensions.RedactionHmacKey=(hidden)",
            "Release Super.Extensions.TraceIdFromJobKey=true",
            "Release Super.Future.Id=(hidden)",
            "Release Super.Future.Note=(hidden)",
            "Release Super.Future.Setting=Basic",
            "Release Super.OpenTelemetry.Endpoint=https://otel.contoso.com:4318",
            "Release Super.OpenTelemetry.Headers=(hidden)",
            "Release Super.Orchestrator.PersonalAccessToken=(hidden)"
        ], scan.Items("estate/P", "superSettings").Select(item => $"{item.GetProperty("configuration")} {item.GetProperty("key")}="
            + (item.GetProperty("hidden").GetBoolean() ? "(hidden)" : item.GetProperty("value").GetString())));
        foreach (string hidden in new[] { "Tulip", "River", "jane", "team=orders", "a8Kx93" }) Assert.DoesNotContain(hidden, scan.Json + scan.Csv, StringComparison.Ordinal);
        _fixture.Project("Default");
        Assert.Equal("absent", (await _fixture.ScanAsync(0, _fixture.Estate)).Fact("estate/Default", "superSettings"));
    }

    // The collector knows no list of settings. It relies on the prefix, so every registered key must have it.
    [Fact]
    public void EverySettingKeyHasThePrefix()
    {
        var keys = Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "setting-keys"), "*.cs", SearchOption.AllDirectories).SelectMany(File.ReadLines).Where(line => line.Contains("public const string ", StringComparison.Ordinal)).ToArray();
        Assert.True(keys.Length > 45, $"{keys.Length} keys");
        Assert.All(keys, key => Assert.Contains("= \"Super.", key, StringComparison.Ordinal));
    }
}
