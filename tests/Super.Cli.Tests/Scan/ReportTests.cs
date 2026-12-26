using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Super.Cli.Scan;
using Super.Json.Activities;
using Xunit;

namespace Super.Cli.Tests.Scan;

public sealed class ReportTests : IDisposable
{
    private readonly ScanFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task TwoScansGiveTheSameBytes()
    {
        for (int i = 0; i < 40; i++)
            _fixture.Project($"P{i}", content: $"<ui:HttpClient EndPoint=\"https://host{i}.contoso.com\" /><ui:HttpClient EndPoint=\"https://shared.contoso.com\" />");
        _fixture.Write("P3/Broken.xaml", "<");
        _fixture.Write("P5/Data/Config.json", """{ "Password": "Birch-Lake-7302" }""");
        var first = await _fixture.ScanAsync(1, _fixture.Estate);
        var second = await _fixture.ScanAsync(1, _fixture.Estate);
        foreach (string extension in new[] { ".json", ".csv", ".sarif" })
            Assert.Equal(File.ReadAllBytes(first.File + extension), File.ReadAllBytes(second.File + extension));
        Assert.Equal(first.Output, second.Output);
        foreach (string text in new[] { first.Json, first.Csv, first.Sarif, first.Output }) Assert.DoesNotContain(Path.GetFileName(_fixture.Root), text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyTheOwnerCanReadTheReports()
    {
        _fixture.Project("P");
        var scan = await _fixture.ScanAsync(0, _fixture.Estate);
        if (OperatingSystem.IsWindows()) return; // The folder decides there.
        foreach (string extension in new[] { ".json", ".csv", ".sarif" })
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(scan.File + extension));
    }

    [Fact]
    public async Task NamesCannotChangeTheReport()
    {
        const string name = "=HYPERLINK(\\\"https://contoso.com\\\")\\u001b[2J\\n\\u202E,x";
        _fixture.Write("P/project.json", ScanFixture.Manifest().Replace("\"Orders\"", $"\"{name}\"", StringComparison.Ordinal));
        _fixture.Write("P/Main.xaml", "<");
        _fixture.Write("@SUM(A1)/project.json", ScanFixture.Manifest());
        _fixture.Write("@SUM(A1)/Main.xaml", ScanFixture.Workflow(""));
        var scan = await _fixture.ScanAsync(3, _fixture.Estate);
        string[] rows = scan.Csv.Split("\r\n");
        Assert.Equal(4, rows.Length); // The columns, two processes and the end of the last line.
        Assert.Contains("\"'=HYPERLINK(\"\"https://contoso.com\"\")\\u{1B}[2J\u21B5\\u{202E},x\"", scan.Csv, StringComparison.Ordinal);
        foreach (string text in new[] { scan.Json, scan.Sarif, scan.Output, scan.Csv })
            Assert.DoesNotContain(text, c => c is '\u001b' or '\u202E' or (< ' ' and not '\n' and not '\r'));
        Assert.Contains("\"uri\": \"estate/%40SUM%28A1%29", (await SecretIn("@SUM(A1)")).Sarif, StringComparison.Ordinal);
    }

    private Task<Scan> SecretIn(string project)
    {
        _fixture.Write($"{project}/Config.json", """{ "Password": "Birch-Lake-7302" }""");
        return _fixture.ScanAsync(1, _fixture.Estate);
    }

    [Theory]
    [InlineData("=1+1", "\"'=1+1\"")]
    [InlineData("+1", "\"'+1\"")]
    [InlineData("-1", "\"'-1\"")]
    [InlineData("@A1", "\"'@A1\"")]
    [InlineData(" \t=1", "\"' \t=1\"")]
    [InlineData("\uFF1D1", "\"'\uFF1D1\"")]
    [InlineData("a=1, \"b\"", "\"a=1, \"\"b\"\"\"")]
    [InlineData("", "\"\"")]
    public void ProtectsACellOfASpreadsheet(string cell, string expected) => Assert.Equal(expected, ScanWriter.Quote(cell));

    [Fact]
    public void CutsACellThatExcelCannotHold() => Assert.Equal(32_005, ScanWriter.Quote(new string('a', 40_000)).Length);

    [Fact]
    public async Task WritesValidSarif()
    {
        _fixture.Project("P");
        var scan = await SecretIn("P");
        Assert.Empty(JsonSchemaValidator.Validate(scan.Sarif, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "sarif-2.1.0", "sarif-schema-2.1.0.json"))));
        using var sarif = JsonDocument.Parse(scan.Sarif);
        var result = Assert.Single(sarif.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray());
        Assert.Equal("SUPER-SEC-002", result.GetProperty("ruleId").GetString());
        Assert.Equal("Hardcoded password in estate/P/Config.json, Password.", result.GetProperty("message").GetProperty("text").GetString());
    }

    [Fact]
    public void TheSchemaTellsTheStatesApart()
    {
        string schema = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "scan.schema.json"));
        string Report(string fact) => Encoding.UTF8.GetString(ScanWriter.ToJson(new([new("P", false)], 0, 0, []))).Replace("\r", "", StringComparison.Ordinal)
            .Replace("\"dotNet\": {\n        \"state\": \"unknown\"\n      }", $"\"dotNet\": {fact}, \"later\": 1", StringComparison.Ordinal);
        foreach (string fact in new[] { """{ "state": "known", "value": "net8.0" }""", """{ "state": "unknown", "raw": "net9" }""", """{ "state": "absent" }""", """{ "state": "unavailable" }""" })
            Assert.Empty(JsonSchemaValidator.Validate(Report(fact), schema));
        foreach (string fact in new[] { """{ "state": "known" }""", """{ "state": "absent", "value": "net8.0" }""", """{ "state": "known", "value": 8 }""", """{ "state": "empty" }""", "\"net8.0\"" })
            Assert.NotEmpty(JsonSchemaValidator.Validate(Report(fact), schema));
    }

    [Fact]
    public async Task ScansAnEstateInTimeAndCountsItsProcesses()
    {
        string workflow = ScanFixture.Workflow(string.Concat(Enumerable.Repeat("<ui:HttpClient EndPoint=\"https://orders.contoso.com/api\" /><WriteLine Text=\"[&quot;Order &quot; + id]\" />", 100)));
        for (int i = 0; i < 400; i++)
        {
            _fixture.Write($"Area{i % 20}/P{i}/project.json", ScanFixture.Manifest(i % 4 == 0 ? "Legacy" : "Windows"));
            _fixture.Write($"Area{i % 20}/P{i}/Main.xaml", workflow);
            _fixture.Write($"Area{i % 20}/P{i}/Data/Config.xlsx", ScanFixture.Workbook(["Name", "Value"], ["Url", "https://erp.contoso.com"]));
        }
        var time = Stopwatch.StartNew();
        var scan = await _fixture.ScanAsync(0, _fixture.Estate);
        // It takes a few seconds on a laptop. The limit only has to catch a cost that grows with the square of the estate.
        Assert.True(time.Elapsed < TimeSpan.FromMinutes(2), $"{time.Elapsed}");
        Assert.Equal(400, scan.Ids.Length);
        Assert.StartsWith("Processes: 400. 300 windows, 100 windows-legacy\n", scan.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NamesWhatItLeavesOut()
    {
        _fixture.Project("P", content: string.Concat(Enumerable.Range(0, ProcessScanner.MaxList + 5).Select(i => $"<ui:HttpClient EndPoint=\"https://host{i}.contoso.com\" />")));
        _fixture.Write("P/Data/large.json", "\"" + new string('a', 3 * 1024 * 1024) + "\"");
        _fixture.Write("P/Data/Config.xlsx", new byte[3 * 1024 * 1024]);
        _fixture.Write("P/Long.cs", new string(' ', 250_001));
        string text = new('a', 250_001);
        _fixture.Write("P/Data/value.json", $$"""{ "Note": "{{text}}", "Other": "{{text}}" }""");
        _fixture.Write("P/Text.xaml", ScanFixture.Workflow($"<WriteLine Text=\"{text}\" />"));
        var scan = await _fixture.ScanAsync(3, _fixture.Estate);
        Assert.Equal(ProcessScanner.MaxList, scan.Items("estate/P", "hosts/workflows").Length);
        Assert.Equal([
            ": The process has more than 1000 hosts or secret findings of one kind. The report has the first 1000.",
            "Data/Config.xlsx: The workbook is larger than 2 MiB. It was not read.",
            "Data/large.json: A value is longer than 250000 characters. The rest of it was not checked for secrets.",
            "Data/large.json: The file is larger than 2 MiB. The rest was not read.",
            "Data/value.json: A value is longer than 250000 characters. The rest of it was not checked for secrets.",
            "Long.cs: The code is longer than 250000 characters. The rest was not read.",
            "Text.xaml: A value is longer than 250000 characters. The rest of it was not checked for secrets."
        ], Scan.Texts(scan.Process("estate/P")));
    }

    // Azure Pipelines and GitHub Actions run commands that a program prints. The files keep the real names.
    [Fact]
    public async Task ANameIsNoCommandInTheLogOfAPipeline()
    {
        const string name = "##vso[task.setvariable variable=a]b";
        _fixture.Write(name + "/project.json", "{ \"studioVersion\": \"26.10.1.0\", \"targetFramework\": \"::warning::Later\", ");
        _fixture.Project("P", ScanFixture.Manifest("::warning::Later"));
        var scan = await _fixture.ScanAsync(3, _fixture.Estate);
        Assert.Contains("estate/" + name, scan.Ids);
        Assert.Contains("task.setvariable", scan.Output, StringComparison.Ordinal);
        Assert.Contains("warning", scan.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("##", scan.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("::", scan.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FollowsNoLink()
    {
        if (OperatingSystem.IsWindows()) return; // Local policy may forbid link creation.
        _fixture.Project("P");
        string outside = Directory.CreateDirectory(Path.Combine(_fixture.Root, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "settings.json"), """{ "Password": "Birch-Lake-7302" }""");
        File.CreateSymbolicLink(Path.Combine(_fixture.Estate, "P", "settings.json"), Path.Combine(outside, "settings.json"));
        Directory.CreateSymbolicLink(Path.Combine(_fixture.Estate, "P", "Data"), outside);
        Assert.Empty((await _fixture.ScanAsync(0, _fixture.Estate)).Secrets("estate/P", "configuration"));

        // The row stays, because the folder is a project. The file behind the link is somewhere else.
        File.WriteAllText(Path.Combine(outside, "project.json"), ScanFixture.Manifest().Replace("Orders", "Outside", StringComparison.Ordinal));
        _fixture.Write("P/Linked/Main.xaml", ScanFixture.Workflow("<ui:HttpClient EndPoint=\"https://linked.contoso.com\" />"));
        File.CreateSymbolicLink(Path.Combine(_fixture.Estate, "P", "Linked", "project.json"), Path.Combine(outside, "project.json"));
        Directory.CreateDirectory(Path.Combine(_fixture.Estate, "Secret"));
        File.CreateSymbolicLink(Path.Combine(_fixture.Estate, "Secret", "project.json"), Path.Combine(outside, "settings.json"));
        var scan = await _fixture.ScanAsync(3, _fixture.Estate);
        Assert.Equal(["estate/P", "estate/P/Linked", "estate/Secret"], scan.Ids);
        foreach (string id in new[] { "estate/P/Linked", "estate/Secret" })
        {
            Assert.Equal(["project.json: The file is a link. It was not read."], Scan.Texts(scan.Process(id)));
            Assert.Equal("unknown", scan.Fact(id, "name"));
            Assert.Empty(scan.Secrets(id, "configuration"));
        }
        Assert.Equal(["https://linked.contoso.com 1"], scan.Hosts("estate/P/Linked", "workflows"));
        Assert.Empty(scan.Hosts("estate/P", "workflows"));
        Assert.DoesNotContain("Outside", scan.Json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileInTheCloudIsNotLeftOut()
    {
        if (!OperatingSystem.IsWindows()) return;
        _fixture.Project("P");
        CloudFile.Mark(_fixture.Write("P/settings.json", """{ "Password": "Birch-Lake-7302" }"""));
        var scan = await _fixture.ScanAsync(3, _fixture.Estate);
        Assert.Contains(Scan.Texts(scan.Process("estate/P")), text => text.StartsWith("settings.json: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ABackslashInTheNameOfAFileStaysThere()
    {
        if (OperatingSystem.IsWindows()) return;
        _fixture.Project("P");
        _fixture.Write("P/config\\settings.json", """{ "Password": "Birch-Lake-7302" }""");
        Assert.Contains("config\\settings.json", Assert.Single((await _fixture.ScanAsync(1, _fixture.Estate)).Secrets("estate/P", "configuration")));
    }

    [Fact]
    public async Task StopsWhenCancelled()
    {
        _fixture.Project("P");
        string report = Path.Combine(_fixture.Root, "cancelled.json");
        var (code, output, error) = await _fixture.RunAsync(new CancellationToken(true), _fixture.Estate, "--json", report);
        Assert.Equal((2, "", "Scan cancelled.\n"), (code, output, error));
        Assert.False(File.Exists(report));
    }

    [Fact]
    public async Task RefusesWrongOptionsBeforeTheScan()
    {
        _fixture.Project("P");
        string file = Path.Combine(_fixture.Root, "report.json"), estate = _fixture.Estate;
        File.WriteAllText(file, "mine");
        foreach (string[] args in new string[][]
        {
            [], ["--json", file], [estate, "--repos", file], [estate, "--feed", "x"], [estate, "--unknown"], [estate, "--json"], [estate, "--json", "a", "--json", "b"],
            [estate, "--configfile", file], [estate, "--analysis", estate, "--uip", file]
        }) Assert.Equal((2, "", ScanCommand.Usage + "\n"), await _fixture.RunAsync(args));
        foreach (var (args, message) in new (string[], string)[]
        {
            ([estate, "--json", file], "Use a new output file for each report."),
            ([estate, "--json", file + "1", "--csv", file + "1"], "Use a new output file for each report."),
            ([estate, estate], "Name each input once."),
            ([Path.Combine(estate, "P", "Main.xaml")], "Expected folders with projects and .nupkg files that exist."),
            ([estate, "--uip", file + "1"], "The program of --uip does not exist. Write its full path.")
        }) Assert.Equal((2, "", message + "\n"), await _fixture.RunAsync(args));
        Assert.Equal("mine", File.ReadAllText(file));
        Assert.Equal((0, ScanCommand.Usage + "\n", ""), await _fixture.RunAsync("--help"));
    }

    /// <summary>The name of a folder that is a synthetic GitHub token.</summary>
    internal static string Secret(string key) => "ghp_" + string.Concat(Enumerable.Repeat("a8Kx9", 7)) + key;

    // Both folders look the same without the secret in their names.
    [Fact]
    public async Task EachProcessHasItsOwnId()
    {
        foreach (string key in new[] { "a", "b" }) _fixture.Project(Secret(key), ScanFixture.Manifest().Replace("Orders", "Orders " + key, StringComparison.Ordinal));
        _fixture.Project(Secret("a") + "/Below");
        _fixture.Project(Secret("b") + "/Below");
        var scan = await _fixture.ScanAsync(0, _fixture.Estate);
        Assert.Equal(["(hidden: GitHub token)", "(hidden: GitHub token)-2", "(hidden: GitHub token)/Below", "(hidden: GitHub token)/Below-2"],
            scan.Ids.Select(id => id["estate/".Length..]).Order(StringComparer.Ordinal));
        Assert.Equal(["Orders a", "Orders b"], [scan.Fact("estate/(hidden: GitHub token)", "name"), scan.Fact("estate/(hidden: GitHub token)-2", "name")]);
        Assert.Equal(scan.Json, (await _fixture.ScanAsync(0, _fixture.Estate)).Json);

        // As inputs of their own, they also differ in the problems.
        string empty = Directory.CreateDirectory(Path.Combine(_fixture.Root, Secret("c"))).FullName;
        scan = await _fixture.ScanAsync(3, Path.Combine(_fixture.Estate, Secret("a")), Path.Combine(_fixture.Estate, Secret("b")), empty);
        Assert.Equal(["(hidden: GitHub token)", "(hidden: GitHub token)-2", "(hidden: GitHub token)-2/Below", "(hidden: GitHub token)/Below"], scan.Ids.Order(StringComparer.Ordinal));
        Assert.Equal(["(hidden: GitHub token)-3: The folder has no project.json."], scan.Problems);
    }

    [Fact]
    public void SaysWhenTheLimitLeavesFilesOut()
    {
        _fixture.Write("P/project.json", ScanFixture.Manifest());
        _fixture.Write("P/a.txt", "");
        Directory.CreateDirectory(Path.Combine(_fixture.Estate, "P", "b"));
        ProcessFiles Files(int limit) => new FolderFiles(Path.Combine(_fixture.Estate, "P"), new HashSet<string>(), default, limit);
        // An empty folder hides nothing.
        Assert.Empty(Files(2).Problems);
        Assert.False(Files(2).MayHide("b/c.txt"));

        _fixture.Write("P/b/c.txt", "");
        Assert.Equal([new Problem("", "The project has more than 2 files. The rest was not read.")], Files(2).Problems);
        Assert.True(Files(2).MayHide("b/c.txt"));
        Assert.Equal(["a.txt", "b/c.txt", "project.json"], Files(3).Paths);
        Assert.Empty(Files(3).Problems);
    }

    [Fact]
    public async Task GivesInputsWithOneNameANumber()
    {
        _fixture.Project("a/robots/P");
        _fixture.Project("b/robots/P");
        var scan = await _fixture.ScanAsync(3, Path.Combine(_fixture.Estate, "a", "robots"), Path.Combine(_fixture.Estate, "b", "robots"), Directory.CreateDirectory(Path.Combine(_fixture.Estate, "c")).FullName);
        Assert.Equal(["robots/P", "robots-2/P"], scan.Ids);
        Assert.Equal(["c: The folder has no project.json."], scan.Problems);
    }
}
