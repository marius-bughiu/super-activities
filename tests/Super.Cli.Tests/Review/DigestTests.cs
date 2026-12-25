using System.Text;
using System.Text.RegularExpressions;
using Super.Cli.Review;
using Xunit;
using static Super.Cli.Tests.Review.ReviewFixture;

namespace Super.Cli.Tests.Review;

public sealed class DigestTests : IDisposable
{
    private static readonly string Framework = Path.Combine(AppContext.BaseDirectory, "Data", "Review", "Framework.xaml");
    private readonly ReviewFixture _folder = new();

    // docs/digest.md states the budget and the measured sizes.
    [Fact]
    public async Task AFrameworkWorkflowStaysInTheDocumentedBudget()
    {
        long source = new FileInfo(Framework).Length;
        string digest = await DigestAsync(0, Framework);
        int size = Encoding.UTF8.GetByteCount(digest);
        Assert.InRange(source, 60_000, 80_000);
        Assert.True(size <= 9_000, $"{size} bytes from {source}.");
        Assert.DoesNotContain("Left out", digest);
        // The file has no secret.
        Assert.DoesNotContain("(hidden", digest);
        // Every activity, argument and variable is there.
        foreach (Match name in Regex.Matches(File.ReadAllText(Framework), "DisplayName=\"([^\"&]+)\"")) Assert.Contains($"\"{name.Groups[1].Value}\"", digest);
        Assert.Contains("\n in in_QueueName String\n", digest);
        Assert.Contains("\n  var TransactionNumber Int32 = 1\n", digest);
        Assert.Contains("Transitions: Transition \"No transaction\" @", digest);
        Assert.Contains(" To=-> \"End\" Condition=[Transaction Is Nothing]\n", digest);
        Assert.DoesNotContain("HintSize", digest);
    }

    [Theory]
    [InlineData(4_000)]
    [InlineData(6_000)]
    [InlineData(7_000)]
    [InlineData(9_000)]
    public async Task TheLimitHoldsAndTheLastLineNamesWhatIsMissing(int limit)
    {
        string digest = await DigestAsync(0, Framework, "--max-size", limit.ToString());
        Assert.InRange(Encoding.UTF8.GetByteCount(digest), limit / 4, limit);
        if (limit == 9_000) return;
        Assert.Matches(@"\nLeft out: property values(?:, \d+ activit(?:y|ies) below level \d+)?\. Use one file or a higher --max-size\.\n\z", digest);
        // The outer structure stays.
        Assert.Contains("State \"Initialization\"", digest);
    }

    [Fact]
    public async Task AProjectStartsWithItsMainWorkflow()
    {
        string digest = await DigestAsync(0, Sample("after"));
        string shown = File.ReadAllText(Path.Combine(Sample("after"), "..", "digest.txt")).ReplaceLineEndings("\n");
        Assert.Equal(shown, digest);
        Assert.Equal(digest, await DigestAsync(0, Path.Combine(Sample("after"), "project.json")));
        Assert.True(digest.IndexOf("Main.xaml: ", StringComparison.Ordinal) < digest.IndexOf("Workflows/PostInvoice.xaml: ", StringComparison.Ordinal));
        // A folder without other help shows the same workflow.
        Assert.Contains("\nMain.xaml: 6 activities\n", digest);
    }

    // Upper and lower case mean nothing to Windows.
    [Fact]
    public async Task ThePathOfAProjectCanHaveOtherLetters()
    {
        string manifest = _folder.Write("Project.json", """{ "name": "Other", "main": "start.XAML" }""");
        foreach (string name in new[] { "Start.xaml", "Always.xaml" }) _folder.Write(name, "<Sequence xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\" />");
        string digest = await DigestAsync(0, _folder.Root);
        Assert.StartsWith("Project \"Other\" (Process, Windows - Legacy, VisualBasic), main start.XAML\nStart.xaml: 1 activity\n", digest);
        Assert.Equal(digest, await DigestAsync(0, manifest));
        // A folder on Linux can have both. The path says which one counts.
        string second = _folder.Write("project.json", """{ "name": "Second" }""");
        bool both = Directory.GetFiles(_folder.Root, "*.json").Length == 2;
        Assert.StartsWith("Project \"Second\"", await DigestAsync(0, _folder.Root));
        Assert.StartsWith("Project \"Second\"", await DigestAsync(0, second));
        Assert.StartsWith(both ? "Project \"Other\"" : "Project \"Second\"", await DigestAsync(0, manifest));
    }

    [Fact]
    public async Task ManyFilesAreCutBehindTheFirstOnes()
    {
        _folder.Write("project.json", """{ "name": "Large", "main": "Z.xaml" }""");
        _folder.Write("Z.xaml", "<Sequence xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\" />");
        for (int i = 0; i < 400; i++) _folder.Write($"Workflows/A long name of a workflow {i}.xaml", "<Sequence xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\" />");
        string digest = await DigestAsync(0, _folder.Root, "--max-size", "4000");
        Assert.InRange(Encoding.UTF8.GetByteCount(digest), 3_000, 4_000);
        Assert.StartsWith("Project \"Large\" (Process, Windows - Legacy, VisualBasic), main Z.xaml\nZ.xaml: 1 activity\n", digest);
        Assert.Matches(@"\nLeft out: property values, all activities, \d+ more lines\. Use one file or a higher --max-size\.\n\z", digest);
    }

    [Fact]
    public async Task ProjectsWithoutWorkflowsAndBrokenFilesAreReported()
    {
        Assert.Contains("Expected a XAML file or a folder with a project.json", await DigestAsync(2, _folder.Root));
        Assert.Contains("does not exist", await DigestAsync(2, Path.Combine(_folder.Root, "Missing.xaml")));
        Assert.StartsWith("super digest <file.xaml", await DigestAsync(2, "a", "b"));
        _folder.Write("project.json", "{");
        Assert.Contains("Invalid JSON.", await DigestAsync(2, _folder.Root));
        foreach (string root in new[] { "[]", "5", "null", "\"text\"", """[{ "name": "a" }]""" })
        {
            _folder.Write("project.json", root);
            Assert.Contains("project.json has no JSON object.", await DigestAsync(2, _folder.Root));
        }
        _folder.Write("project.json", "{}");
        Assert.Equal("Project \"\" (Process, Windows - Legacy, VisualBasic), main not set\n", await DigestAsync(0, _folder.Root));
        _folder.Write("Bad.xaml", "<a");
        Assert.EndsWith("\nBad.xaml: not readable. Invalid or unsupported XML.\n", await DigestAsync(3, _folder.Root));
    }

    [Fact]
    public async Task AFileThatCannotBeOpenedIsReported()
    {
        const string sequence = "<Sequence xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\" DisplayName=\"Steps\" />";
        string project = _folder.Write("project.json", """{ "name": "Shop", "main": "Main.xaml" }"""), locked = _folder.Write("Locked.xaml", sequence);
        _folder.Write("Main.xaml", sequence);
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            string digest = await DigestAsync(3, _folder.Root);
            Assert.Contains("\n Sequence \"Steps\" @1\n", digest);
            Assert.EndsWith("\nLocked.xaml: not readable. The file cannot be opened. Check its permissions and whether another program locks it.\n", digest);
            Assert.DoesNotContain(_folder.Root, digest);
        }
        using (new FileStream(project, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Contains("project.json cannot be opened. Check its permissions", await DigestAsync(2, _folder.Root));
    }

    [Fact]
    public async Task AFlowchartShowsItsConnections()
    {
        string digest = await DigestAsync(0, Path.Combine(AppContext.BaseDirectory, "Data", "Review", "Flowchart.xaml"));
        Assert.Contains("Assign \"Count open invoices\" @", digest);
        Assert.Contains(" Next=-> \"Any left\" To=[open] Value=[invoices.Count(", digest);
        Assert.Contains("FlowDecision \"Any left\" @", digest);
        Assert.Contains("Cases[\"mail\"]=-> \"Log unknown\"", digest);
        Assert.Contains("var text String = Reminder", digest);
    }

    [Fact]
    public async Task ABranchShowsItsConditionAboveItsActivities()
    {
        string digest = await DigestAsync(0, Path.Combine(AppContext.BaseDirectory, "Data", "Review", "ElseIf.xaml"));
        Assert.Contains("\n   ElseIfs: IfElseIfBlock @19 Condition=[amount > 100]\n    Then: Sequence \"Small\" @24\n     LogMessage \"Pay without approval\" @25 ", digest);
        Assert.Contains("\n   Else: Sequence \"Otherwise\" @31\n", digest);
    }

    // A step can be an expression, or lead to another step. A text in brackets is no expression.
    [Fact]
    public async Task EveryStepHasItsLine()
    {
        string file = _folder.Write("Main.xaml", """
            <Activity x:Class="Main" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Sequence DisplayName="Main">
                <CSharpValue x:TypeArguments="x:Int32">10 / divisor</CSharpValue>
                <VisualBasicValue x:TypeArguments="x:Int32" DisplayName="Divide" ExpressionText="20 / divisor" />
                <WriteLine x:Name="line" DisplayName="Log" Text="done" />
                <Literal x:TypeArguments="x:String" Value="[a]" />
                <x:Reference>line</x:Reference>
              </Sequence>
            </Activity>
            """);
        Assert.Contains("""
             Sequence "Main" @2
              CSharpValue(Int32) @3 ExpressionText=[10 / divisor]
              VisualBasicValue(Int32) "Divide" @4 ExpressionText=[20 / divisor]
              WriteLine "Log" @5 Text=done
              Literal(String) @6 Value="[a]"
              Reference @7 Value=-> "Log"
            """.ReplaceLineEndings("\n"), await DigestAsync(0, file));
    }

    // The only activity of a workflow can be an expression as well.
    [Theory]
    [InlineData("""<Literal x:TypeArguments="x:String" Value="done" />""", "Literal(String) @3 Value=done")]
    [InlineData("""<CSharpValue x:TypeArguments="x:Int32">10 / divisor</CSharpValue>""", "CSharpValue(Int32) @3 ExpressionText=[10 / divisor]")]
    [InlineData("""<VisualBasicValue x:TypeArguments="x:Int32" DisplayName="Divide" ExpressionText="20 / divisor" />""", "VisualBasicValue(Int32) \"Divide\" @3 ExpressionText=[20 / divisor]")]
    public async Task AWorkflowCanConsistOfOneExpression(string activity, string expected)
    {
        string With(string text) => $"""
            <Activity x:Class="Main" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <x:Members><x:Property Name="divisor" Type="InArgument(x:Int32)" /></x:Members>
              {text}
            </Activity>
            """;
        string digest = await DigestAsync(0, _folder.Write("Main.xaml", With(activity)));
        Assert.Contains($"\n {expected}\n", digest);
        Assert.Contains("1 activity", digest);
    }

    public void Dispose() => _folder.Dispose();
}
