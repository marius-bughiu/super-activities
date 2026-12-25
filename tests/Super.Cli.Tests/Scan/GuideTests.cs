using System.Diagnostics;
using System.Text.RegularExpressions;
using Super.Cli.Scan;
using Xunit;

namespace Super.Cli.Tests.Scan;

/// <summary>Runs the queries of docs/scan.md with jq, which the runners of GitHub have.</summary>
public sealed class GuideTests : IDisposable
{
    private readonly ScanFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task TheQueriesOfTheGuideAnswerTheirQuestions()
    {
        string guide = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "scan.md")).Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] queries = Regex.Matches(guide, "jq -r '([^']+)' estate\\.json").Select(match => match.Groups[1].Value).ToArray();
        Assert.Equal(7, queries.Length);
        string? jq = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(Path.IsPathFullyQualified)
            .Select(folder => Path.Combine(folder, OperatingSystem.IsWindows() ? "jq.exe" : "jq")).FirstOrDefault(File.Exists);
        if (jq == null)
        {
            Assert.True(Environment.GetEnvironmentVariable("CI") == null, "Install jq on this runner.");
            return;
        }

        const string excel = "\"UiPath.Excel.Activities\": \"[2.24.4]\"";
        _fixture.Project("Legacy", ScanFixture.Manifest("Legacy", dotNet: null));
        _fixture.Project("Old", ScanFixture.Manifest(dotNet: "net6.0", dependencies: excel), initialized: true);
        _fixture.Project("New", ScanFixture.Manifest(dotNet: "net10.0", dependencies: excel), "<ui:HttpClient EndPoint=\"https://orders.contoso.com/api\" />", initialized: true);
        _fixture.Write("New/Data/Config.xlsx", ScanFixture.Workbook(["Name", "Value"], ["ErpPassword", "Birch-Lake-7302"]));
        _fixture.Project("Unknown", ScanFixture.Manifest(dotNet: null), initialized: true);
        _fixture.Package("Compiled", "net8.0", "", ("content/project.json", ScanFixture.Manifest()));
        var scan = await _fixture.ScanAsync(1, _fixture.Estate, Path.Combine(_fixture.Root, "feed", "Compiled.1.2.0.nupkg"));

        string[][] expected =
        [
            ["estate/Legacy"], ["estate/Old 22.4"], ["estate/Unknown "], ["estate/Legacy"], ["estate/New", "estate/Old"],
            ["estate/New https://orders.contoso.com"], ["estate/New SUPER-SEC-002 Data/Config.xlsx Settings!B2 password"]
        ];
        foreach (var (query, answer) in queries.Zip(expected)) Assert.Equal(answer, Run(jq, query, scan.File + ".json"));
    }

    [Fact]
    public async Task TheGuideNamesEveryOptionAndColumnsThatExist()
    {
        _fixture.Project("P");
        string columns = (await _fixture.ScanAsync(0, _fixture.Estate)).Csv.TrimStart('\uFEFF').Split("\r\n")[0];
        // Spreadsheets of other people depend on this row. Add a new column at the end.
        Assert.StartsWith("id,kind,sources,complete,name,version,type,compatibility,dotNet,minimumRobotVersion,studioVersion,expressionLanguage,dependencies,entryPoints,"
            + "superInitializeFirst,superPackages,superSettings,workflowHosts,configurationHosts,workflowSecrets,configurationSecrets,analyzerErrors,analyzerWarnings,problems",
            columns, StringComparison.Ordinal);
        string guide = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "scan.md"));
        foreach (Match option in Regex.Matches(ScanCommand.Usage, "--[a-z]+")) Assert.Contains(option.Value, guide, StringComparison.Ordinal);
        foreach (Match column in Regex.Matches(guide, "[Cc]olumns? `([A-Za-z]+)`(?: and `([A-Za-z]+)`)?"))
            foreach (Group name in column.Groups.Values.Skip(1).Where(group => group.Success)) Assert.Contains(name.Value, columns.Split(','));
    }

    private static string[] Run(string jq, string query, string file)
    {
        var start = new ProcessStartInfo(jq) { RedirectStandardOutput = true };
        foreach (string argument in new[] { "-r", query, file }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output.Replace("\r", "", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }
}
