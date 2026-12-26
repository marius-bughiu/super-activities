using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Super.Cli.Tests.Scan;

/// <summary>The report comes from UiPath CLI 1.208.0. Data/README.md has its source.</summary>
public sealed class AnalysisTests : IDisposable
{
    private static readonly string Recorded = Path.Combine(AppContext.BaseDirectory, "Data", "scan", "uip-rpa-analyze.json");
    private readonly ScanFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private string Analysis(string name, string content)
    {
        string folder = Path.Combine(_fixture.Root, "analysis"), file = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return folder;
    }

    private static string[] Findings(Scan scan, string id) => scan.Process(id).GetProperty("analysis").GetProperty("value").GetProperty("findings").EnumerateArray()
        .Select(item => $"{item.GetProperty("rule")} {item.GetProperty("level")} {item.GetProperty("file")}: {item.GetProperty("name")} x{item.GetProperty("count")}").ToArray();

    [Fact]
    public async Task ImportsRecordedReports()
    {
        _fixture.Project("Orders");
        _fixture.Project("Invoices");
        _fixture.Project("Stock");
        Analysis("estate/Invoices.json", "{ \"Result\": \"Failure\" }");
        Analysis("estate/Unknown.json", "{}");
        var scan = await _fixture.ScanAsync(1, _fixture.Estate, "--analysis", Analysis("estate/Orders.json", File.ReadAllText(Recorded)));
        Assert.Equal(["ST-USG-034 warning : Automation Hub URL x1", "SUPER-001 error Main.xaml: Super Initialize must run first x1"], Findings(scan, "estate/Orders"));
        var value = scan.Process("estate/Orders").GetProperty("analysis").GetProperty("value");
        Assert.Equal("uip rpa analyze", value.GetProperty("tool").GetString());
        // The output of uip has neither of the two.
        foreach (string name in new[] { "version", "policy" }) Assert.Equal("unknown", value.GetProperty(name).GetProperty("state").GetString());
        Assert.Equal("unknown", scan.Fact("estate/Invoices", "analysis"));
        Assert.Equal([": The analyzer report cannot be read."], Scan.Texts(scan.Process("estate/Invoices")));
        Assert.Equal("absent", scan.Fact("estate/Stock", "analysis"));
        Assert.Equal(["estate/Unknown.json: No process has the ID of this analyzer report."], scan.Problems);
        Assert.DoesNotContain("/home/runner", scan.Json + scan.Sarif, StringComparison.Ordinal);
        Assert.Contains("\"text\": \"Super Initialize must run first in estate/Orders/Main.xaml. Findings: 1.\"", scan.Sarif, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AReportBehindALinkIsNotRead()
    {
        if (OperatingSystem.IsWindows()) return; // Local policy may forbid link creation.
        foreach (string project in new[] { "Orders", "Area/Stock" }) _fixture.Project(project);
        string outside = Path.Combine(Directory.CreateDirectory(Path.Combine(_fixture.Root, "outside")).FullName, "Stock.json");
        File.Copy(Recorded, outside);
        string folder = Analysis("estate/Orders.json", "");
        File.Delete(Path.Combine(folder, "estate", "Orders.json"));
        File.CreateSymbolicLink(Path.Combine(folder, "estate", "Orders.json"), outside);
        Directory.CreateSymbolicLink(Path.Combine(folder, "estate", "Area"), Path.GetDirectoryName(outside)!);
        var scan = await _fixture.ScanAsync(3, _fixture.Estate, "--analysis", folder);
        foreach (string id in scan.Ids)
        {
            Assert.Equal("unknown", scan.Fact(id, "analysis"));
            Assert.Equal([": The analyzer report cannot be read."], Scan.Texts(scan.Process(id)));
        }

        // The folder itself is the choice of the user.
        string link = Path.Combine(_fixture.Root, "link");
        File.Delete(Path.Combine(folder, "estate", "Orders.json"));
        Directory.Delete(Path.Combine(folder, "estate", "Area"));
        File.Copy(outside, Path.Combine(folder, "estate", "Orders.json"));
        Directory.CreateSymbolicLink(link, folder);
        Assert.Equal(2, Findings(await _fixture.ScanAsync(1, _fixture.Estate, "--analysis", link), "estate/Orders").Length);
    }

    [Fact]
    public async Task OnlyAnErrorOfTheAnalyzerIsAFinding()
    {
        _fixture.Project("Orders");
        string folder = Analysis("estate/Orders.json", File.ReadAllText(Recorded).Replace("\"Level\": \"Error\"", "\"Level\": \"Warning\"", StringComparison.Ordinal)
            .Replace("\"Error\": 1", "\"Error\": 0", StringComparison.Ordinal).Replace("\"Warning\": 1", "\"Warning\": 2", StringComparison.Ordinal));
        var scan = await _fixture.ScanAsync(0, _fixture.Estate, "--analysis", folder);
        Assert.Equal(2, Findings(scan, "estate/Orders").Length);
        Assert.EndsWith(",\"0\",\"0\",\"0\",\"2\",\"\"\r\n", scan.Csv, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/home/runner/work/Orders/config/settings.json", "config/settings.json")]
    [InlineData("C:\\work\\Orders\\config\\settings.json", "config/settings.json")]
    [InlineData("C:\\work\\Orders\\config/settings.json", "config/settings.json")]
    [InlineData("settings.json", "settings.json")]
    [InlineData("C:\\work\\Orders", "")]
    public async Task FindsTheFileOfAFindingFromAnySystem(string path, string file)
    {
        _fixture.Project("Orders");
        _fixture.Write("Orders/config/settings.json", "{}");
        _fixture.Write("Orders/settings.json", "{}");
        Assert.Equal(file, await FileOfAsync(path));
    }

    [Fact]
    public async Task ABackslashInAFileNameIsNoFolder()
    {
        if (OperatingSystem.IsWindows()) return;
        _fixture.Project("Orders");
        _fixture.Write("Orders/config\\settings.json", "{}");
        const string path = "/home/runner/work/Orders/config\\settings.json";
        Assert.Equal("config\\settings.json", await FileOfAsync(path));
        // With both names, each finding stays at its own file.
        _fixture.Write("Orders/config/settings.json", "{}");
        Assert.Equal("config\\settings.json", await FileOfAsync(path));
        Assert.Equal("config/settings.json", await FileOfAsync("/home/runner/work/Orders/config/settings.json"));
    }

    // Moves the recorded finding with a file to another path.
    private async Task<string> FileOfAsync(string path)
    {
        string report = Regex.Replace(File.ReadAllText(Recorded), "\"FilePath\": \"[^\"]*Main.xaml\"", _ => "\"FilePath\": " + JsonSerializer.Serialize(path));
        var scan = await _fixture.ScanAsync(1, _fixture.Estate, "--analysis", Analysis("estate/Orders.json", report));
        return scan.Process("estate/Orders").GetProperty("analysis").GetProperty("value").GetProperty("findings").EnumerateArray()
            .Single(finding => finding.GetProperty("rule").GetString() == "SUPER-001").GetProperty("file").GetString()!;
    }

    [Fact]
    public async Task AReportWithoutPermissionIsNoMissingOne()
    {
        foreach (string project in new[] { "Open/Orders", "Open/Locked", "Closed/Stock", "New" }) _fixture.Project(project);
        string recorded = File.ReadAllText(Recorded), folder = Analysis("estate/Open/Orders.json", recorded);
        Analysis("estate/Open/Locked.json", recorded);
        Analysis("estate/Closed/Stock.json", recorded);
        if (!_fixture.Restrict(Path.Combine(folder, "estate", "Open", "Locked.json"), UnixFileMode.None)) return;
        _fixture.Restrict(Path.Combine(folder, "estate", "Closed"), UnixFileMode.None);
        var scan = await _fixture.ScanAsync(1, _fixture.Estate, "--analysis", folder);
        Assert.Equal(2, Findings(scan, "estate/Open/Orders").Length);
        Assert.Equal("absent", scan.Fact("estate/New", "analysis"));
        foreach (string id in new[] { "estate/Open/Locked", "estate/Closed/Stock" })
        {
            Assert.Equal("unknown", scan.Fact(id, "analysis"));
            Assert.Equal([": The analyzer report cannot be read."], Scan.Texts(scan.Process(id)));
        }
        Assert.Equal(["estate/Closed: The folder with analyzer reports cannot be read."], scan.Problems);

        // Without any report, the rest of the scan still counts.
        _fixture.Restrict(folder, UnixFileMode.None);
        scan = await _fixture.ScanAsync(3, _fixture.Estate, "--analysis", folder);
        Assert.Equal("windows", scan.Fact("estate/New", "compatibility"));
        Assert.All(scan.Ids, id => Assert.Equal("unknown", scan.Fact(id, "analysis")));
        Assert.Equal([": The folder with analyzer reports cannot be read."], scan.Problems);
    }

    [Fact]
    public async Task AReportHasTheIdOfTheProcessInItsName()
    {
        foreach (string name in new[] { "a", "b", "b/Below" }) _fixture.Project(ReportTests.Secret(name));
        bool windows = OperatingSystem.IsWindows(); // No file can have a colon in its name there.
        string folder = Directory.CreateDirectory(Path.Combine(_fixture.Root, "analysis")).FullName;
        if (!windows) Analysis("estate/(hidden: GitHub token)-2.json", File.ReadAllText(Recorded));
        var scan = await _fixture.ScanAsync(windows ? 0 : 1, _fixture.Estate, "--analysis", folder);
        Assert.Equal(["absent", "absent"], [scan.Fact("estate/(hidden: GitHub token)", "analysis"), scan.Fact("estate/(hidden: GitHub token)/Below", "analysis")]);
        if (!windows) Assert.Equal(2, Findings(scan, "estate/(hidden: GitHub token)-2").Length);
        Assert.True(scan.Report.GetProperty("complete").GetBoolean());
    }

    // The stand-in does what the real program does to a project: it writes into the folder.
    private string Program(string output)
    {
        string text = Path.Combine(_fixture.Root, "output.json"), program = Path.Combine(_fixture.Root, OperatingSystem.IsWindows() ? "uip.cmd" : "uip");
        File.WriteAllText(text, output);
        File.WriteAllText(program, OperatingSystem.IsWindows()
            ? $"@echo off\r\nif \"%1\"==\"--version\" (echo 1.208.0& exit /b 0)\r\necho %*>>\"{_fixture.Root}\\calls.txt\"\r\necho x>\"%~3\\.local\"\r\ntype \"{text}\"\r\n"
            : $"#!/bin/sh\nif [ \"$1\" = --version ]; then echo 1.208.0; exit 0; fi\necho \"$@\" >> '{_fixture.Root}/calls.txt'\ntest -f \"$3/Data/Config.json\" && echo x > \"$3/.local\"\ncat '{text}'\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return program;
    }

    [Fact]
    public async Task RunsTheProgramForACopyOfEachProject()
    {
        _fixture.Project("Orders");
        _fixture.Write("Orders/Data/Config.json", "{}");
        _fixture.Project("Invoices");
        var files = Directory.GetFiles(_fixture.Estate, "*", SearchOption.AllDirectories);
        var scan = await _fixture.ScanAsync(1, _fixture.Estate, "--uip", Program(File.ReadAllText(Recorded)));
        Assert.Equal(["estate/Invoices", "estate/Orders"], scan.Ids);
        foreach (string id in scan.Ids)
        {
            Assert.Equal(2, Findings(scan, id).Length);
            Assert.Equal("1.208.0", scan.Process(id).GetProperty("analysis").GetProperty("value").GetProperty("version").GetProperty("value").GetString());
        }
        Assert.Equal(files, Directory.GetFiles(_fixture.Estate, "*", SearchOption.AllDirectories));
        string[] calls = File.ReadAllLines(Path.Combine(_fixture.Root, "calls.txt"));
        Assert.Equal(2, calls.Length);
        Assert.All(calls, call => Assert.Matches("^rpa analyze .*super-scan-.*--log-level info --output json", call));
        Assert.All(calls, call => Assert.DoesNotContain(_fixture.Estate, call, StringComparison.Ordinal));
    }

    // A program that still runs can hold a file on Windows. A folder without write permission does the same here.
    [Fact]
    public async Task ACopyThatStaysIsAProblemAndNoFailure()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) return;
        _fixture.Project("Orders");
        string program = Program(File.ReadAllText(Recorded));
        File.AppendAllText(program, "if [ \"$1\" = rpa ]; then mkdir \"$3/held\"; echo x > \"$3/held/x\"; chmod 500 \"$3/held\"; fi\n");
        string? left = null;
        try
        {
            string name = Path.Combine(_fixture.Root, "held.json");
            var (code, _, error) = await _fixture.RunAsync(_fixture.Estate, "--uip", program, "--json", name);
            left = Regex.Match(error, "^The private folder (.+) cannot be deleted\\.").Groups[1].Value;
            Assert.Contains("super-scan-", left, StringComparison.Ordinal);
            Assert.Equal(1, code); // The analyzer has an error, which wins over the problem.
            using var report = JsonDocument.Parse(File.ReadAllText(name));
            Assert.Equal([$"{Path.GetFileName(left)}: This private folder in the temporary folder cannot be deleted."], Scan.Texts(report.RootElement));
        }
        finally
        {
            if (Directory.Exists(left))
            {
                foreach (string held in Directory.GetDirectories(left, "held", SearchOption.AllDirectories)) File.SetUnixFileMode(held, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                Directory.Delete(left, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AFailedAnalysisIsNoCleanOne()
    {
        _fixture.Project("Orders");
        var scan = await _fixture.ScanAsync(3, _fixture.Estate, "--uip", Program("uip: restore failed"));
        Assert.Equal("unknown", scan.Fact("estate/Orders", "analysis"));
        Assert.Equal([": uip rpa analyze gave no result. Run it for this project to see why."], Scan.Texts(scan.Process("estate/Orders")));
    }
}
