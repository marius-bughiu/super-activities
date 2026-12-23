using System.Text;
using System.Text.Json;
using Super.Cli.Sarif;
using Xunit;

namespace Super.Cli.Tests;

public sealed class SarifCommandTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Super SARIF command ");
    private string Project => Path.Combine(_root.FullName, "Orders");
    private string Input => Path.Combine(_root.FullName, "private-input.json");
    private string Output => Path.Combine(_root.FullName, "reports", "orders.sarif");
    private const string Report = """
        {"Result":"Failure","Code":"AnalyzeRuleViolation","ErrorCode":"execution_failed",
         "Message":"private-details","Data":{"Success":false,
          "Summary":{"Critical":0,"Error":1,"Warning":0,"Information":0,"Verbose":0},
          "Findings":[{"Level":"Error","ErrorCode":"SUPER-001","RuleName":"Super Initialize must run first",
           "Description":"Place Super Initialize first.","FilePath":"Main.xaml","ActivityIdRef":"Sequence_1"}]}}
        """;

    public SarifCommandTests()
    {
        Directory.CreateDirectory(Project);
        File.WriteAllText(Path.Combine(Project, "project.json"), "{}");
        File.WriteAllText(Path.Combine(Project, "Main.xaml"), """
            <Activity xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                      xmlns:d="http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation">
              <Sequence d:WorkflowViewState.IdRef="Sequence_1"/>
            </Activity>
            """);
        File.WriteAllText(Input, Report);
    }

    [Fact]
    public async Task WritesNewUtf8FileOrStdoutEvenWhenTheAnalyzerStoppedOnAViolation()
    {
        var before = File.ReadAllBytes(Input);
        string[] command = ["sarif", Project, "--input", Input, "--policy", "ops:2026.1", "--repository", _root.FullName];
        var stdout = await Invoke(0, command);
        Assert.DoesNotContain("private", stdout);
        using var json = JsonDocument.Parse(stdout);
        var run = json.RootElement.GetProperty("runs")[0];
        Assert.Equal("ops:2026.1", run.GetProperty("properties").GetProperty("effectivePolicy").GetString());
        var result = Assert.Single(run.GetProperty("results").EnumerateArray());
        var location = result.GetProperty("locations")[0].GetProperty("physicalLocation");
        Assert.Equal("Orders/Main.xaml", location.GetProperty("artifactLocation").GetProperty("uri").GetString());
        Assert.Equal(3, location.GetProperty("region").GetProperty("startLine").GetInt32());
        Assert.Equal("", await Invoke(0, [.. command, "--output", Output]));
        Assert.Equal(Encoding.UTF8.GetBytes(stdout), File.ReadAllBytes(Output));
        Assert.Contains("new output file", await Invoke(2, [.. command, "--output", Output]));
        Assert.Equal(Encoding.UTF8.GetBytes(stdout), File.ReadAllBytes(Output));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(Output)!));
        Assert.Equal(before, File.ReadAllBytes(Input));
    }

    [Fact]
    public async Task SupportsStudioOnlyWhenExplicitAndUsesProjectAsDefaultBase()
    {
        File.WriteAllText(Input, """
            {"arbitrary-key":{"ErrorSeverity":"Warning","ErrorCode":"ST-PRR-004","Description":"Delay",
             "FilePath":"Main.xaml","ActivityIdRef":"Sequence_1"},
             "other":{"ErrorSeverity":"Warning","ErrorCode":"ST-NMG-001","Description":"Check the name.",
             "FilePath":"Main.xaml","Item":{"Type":"Variable","Name":"amount"}}}
            """, Encoding.Unicode);
        string[] command = ["sarif", Path.Combine(Project, "project.json"), "--input", Input];
        Assert.Contains("--studio", await Invoke(2, command));
        string report = await Invoke(0, [.. command, "--studio"]);
        Assert.Contains("Studio.CommandLine.exe", report);
        Assert.Contains("unknown", report);
        Assert.Contains("Main.xaml", report);
        Assert.Contains("Check the name. (Variable amount) (File-level finding.)", report);
        Assert.DoesNotContain("Orders/", report);
    }

    [Theory]
    [InlineData("-h")]
    [InlineData("--help")]
    public async Task HelpNamesTheInputAndFormat(string flag)
    {
        string usage = await Invoke(0, ["sarif", flag]);
        Assert.Contains("--input", usage);
        Assert.Contains("SARIF 2.1.0", usage);
        Assert.Contains("super sarif", Program.Usage);
    }

    [Theory]
    [InlineData("")]
    [InlineData("project")]
    [InlineData("project --input")]
    [InlineData("project --input file --output")]
    [InlineData("project --input file --policy")]
    [InlineData("project --input file --policy file/unsafe")]
    [InlineData("project --input file --policy --secret")]
    [InlineData("project --input file --input file2")]
    [InlineData("project --input file --studio --studio")]
    [InlineData("project --input file --repository --studio")]
    [InlineData("project --input file --other")]
    public async Task RejectsInvalidOptions(string options)
    {
        Assert.Contains("super sarif", await Invoke(2, ["sarif", .. options.Split(' ', StringSplitOptions.RemoveEmptyEntries)]));
    }

    [Fact]
    public async Task FailureAndCancellationNeverLeaveAReportOrEchoDiagnosticDetails()
    {
        string[] command = ["sarif", Project, "--input", Input, "--output", Output];
        Assert.Contains("cancelled", await Invoke(2, command, new CancellationToken(true)));
        foreach (var broken in new[] { Report.Replace("Main.xaml", "../private-input.json"), "private-json",
            Report.Replace("Main.xaml", "private-missing"), Report.Replace("SUPER-001", "") })
        {
            File.WriteAllText(Input, broken);
            Assert.DoesNotContain("private", await Invoke(2, command));
            Assert.False(File.Exists(Output));
        }
    }

    private static async Task<string> Invoke(int expected, string[] args, CancellationToken token = default)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(expected, await SarifCommand.RunAsync(args, output, error, token));
        Assert.Equal("", (expected == 0 ? error : output).ToString());
        return (expected == 0 ? output : error).ToString();
    }

    public void Dispose() => _root.Delete(true);
}
