using System.Text;
using System.Text.Json;
using Super.Cli.Sarif;
using Xunit;

namespace Super.Cli.Tests;

public sealed class SarifWriterTests : IDisposable
{
    private const string Workflow = """
        <Activity xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                  xmlns:d="http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation">
          <Sequence DisplayName="Process" d:WorkflowViewState.IdRef="Sequence_1">
            <WriteLine DisplayName="Check order" d:WorkflowViewState.IdRef="WriteLine_1"/>
            <WriteLine DisplayName="Check order" d:WorkflowViewState.IdRef="WriteLine_2"/>
            <WriteLine>
              <d:WorkflowViewState.IdRef> WriteLine_3 </d:WorkflowViewState.IdRef>
              <WriteLine.DisplayName>Save &amp; exit</WriteLine.DisplayName>
            </WriteLine>
            <Delay DisplayName="Wait"/>
          </Sequence>
        </Activity>
        """;
    private static readonly AnalyzerFinding Finding = new("ST-MRD-011", "Write Line Usage", "warning",
        "Check this activity.", "Use Log Message.", null, "Main.xaml", null, null, null, null);
    private readonly DirectoryInfo _repository = Directory.CreateTempSubdirectory("Super SARIF ");
    private readonly string _project;
    private string Main => Path.Combine(_project, "Main.xaml");

    public SarifWriterTests()
    {
        _project = _repository.CreateSubdirectory("Order #1").FullName;
        File.WriteAllText(Path.Combine(_project, "project.json"), "{}");
        File.WriteAllText(Main, Workflow);
    }

    [Theory]
    [InlineData("WriteLine_2", "Check order", 5)]
    [InlineData("WriteLine_1", "Wait", 4)]
    [InlineData("WriteLine_3", null, 6)]
    [InlineData(null, "Save & exit", 6)]
    [InlineData(null, "Wait", 10)]
    [InlineData("missing", "Wait", 1)]
    [InlineData(null, "Check order", 1)]
    [InlineData(null, "wait", 1)]
    [InlineData(null, null, 1)]
    public void PrefersExactDesignerIdAndOnlyUsesAnUnambiguousDisplayNameWhenIdIsAbsent(
        string? id, string? name, int line)
    {
        File.WriteAllText(Main, Workflow.ReplaceLineEndings("\r\n"), Encoding.Unicode);
        var result = Single(Finding with { IdRef = id, DisplayName = name });
        AssertLocation(result, "Main.xaml", line, line == 1 ? "file" : "activity");
        Assert.Equal(line == 1 ? "Check this activity. (File-level finding.)" : "Check this activity.",
            result.GetProperty("message").GetProperty("text").GetString());
    }

    [Fact]
    public void HighlightsTheQualifiedElementNameInUtf16Columns()
    {
        File.WriteAllText(Main, """
            <Sequence xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:a="urn:custom">
              <!-- 📦 --><a:Review DisplayName="Receive"/>
            </Sequence>
            """);
        var result = Single(Finding with { DisplayName = "Receive" });
        var region = result.GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("region");
        Assert.Equal(2, region.GetProperty("startLine").GetInt32());
        Assert.Equal(2, region.GetProperty("endLine").GetInt32());
        int start = "  <!-- 📦 --><".Length + 1;
        Assert.Equal(start, region.GetProperty("startColumn").GetInt32());
        Assert.Equal(start + "a:Review".Length, region.GetProperty("endColumn").GetInt32());
    }

    [Fact]
    public void DuplicateIdsAndUnreadableXamlKeepTheRealFileAsAnExplicitFallback()
    {
        var finding = Finding with { IdRef = "WriteLine_1", DisplayName = "Wait" };
        File.WriteAllText(Main, Workflow.Replace("WriteLine_2", "WriteLine_1"));
        AssertLocation(Single(finding), "Main.xaml", 1, "file");
        File.WriteAllText(Main, "<Sequence><WriteLine DisplayName='Wait'/>");
        AssertLocation(Single(finding with { IdRef = null }), "Main.xaml", 1, "file");
        File.WriteAllBytes(Main, [0xff, 0x80]);
        AssertLocation(Single(finding), "Main.xaml", 1, "file");
    }

    [Fact]
    public void EncodesEachRepositoryRelativeSegmentAndTreatsAnalyzerTextAsLiteral()
    {
        string child = Directory.CreateDirectory(Path.Combine(_project, "Sub flows")).FullName;
        string file = Path.Combine(child, "Child #1% + 子.xaml");
        File.WriteAllText(file, Workflow);
        var finding = Finding with
        {
            FilePath = @"Sub flows\Child #1% + 子.xaml", IdRef = "WriteLine_2",
            Description = "Value {0} is {\"x\":\"€\"}\nCheck }."
        };
        var map = new SourceMap(Path.Combine(_project, "project.json"), _repository.FullName);
        var relative = Write(map, finding);
        Assert.Equal(relative, Write(map, finding with { FilePath = file }));
        Assert.DoesNotContain(_repository.Name, Encoding.UTF8.GetString(relative));
        var result = Assert.Single(Run(relative).GetProperty("results").EnumerateArray());
        AssertLocation(result, "Order%20%231/Sub%20flows/Child%20%231%25%20%2B%20%E5%AD%90.xaml", 5, "activity");
        Assert.Equal("Value {{0}} is {{\"x\":\"€\"}}\nCheck }}.", result.GetProperty("message").GetProperty("text").GetString());
    }

    [Fact]
    public void ABackslashInAFileNameIsNoFolder()
    {
        if (OperatingSystem.IsWindows()) return;
        File.WriteAllText(Path.Combine(_project, @"Sub\Main.xaml"), Workflow);
        AssertLocation(Single(Finding with { FilePath = @"Sub\Main.xaml" }), "Sub%5CMain.xaml", 1, "file");
        // With both names, each finding stays at its own file.
        File.WriteAllText(Path.Combine(_repository.CreateSubdirectory("Order #1/Sub").FullName, "Main.xaml"), Workflow);
        AssertLocation(Single(Finding with { FilePath = Path.Combine(_project, @"Sub\Main.xaml") }), "Sub%5CMain.xaml", 1, "file");
        AssertLocation(Single(Finding with { FilePath = "Sub/Main.xaml" }), "Sub/Main.xaml", 1, "file");
    }

    [Fact]
    public void ProjectDirectoryAndManifestIdentifyTheSameFile()
    {
        var expected = Single(Finding with { FilePath = "project.json" });
        AssertLocation(expected, "project.json", 1, "file");
        foreach (var path in new[] { ".", _project + Path.DirectorySeparatorChar, Path.Combine(_project, "project.json") })
        {
            var result = Single(Finding with { FilePath = path });
            AssertLocation(result, "project.json", 1, "file");
            Assert.Equal(Fingerprint(expected), Fingerprint(result));
        }
    }

    [Theory]
    [InlineData("Project.JSON")]
    [InlineData("project.json")]
    [InlineData("")]
    public void AManifestKeepsItsSpellingOnTheDisk(string argument)
    {
        // Linux finds a file only by its exact name.
        if (argument != "Project.JSON" && OperatingSystem.IsLinux()) return;
        File.Move(Path.Combine(_project, "project.json"), Path.Combine(_project, "Project.JSON"));
        var map = new SourceMap(Path.Combine(_project, argument), null);
        Assert.Equal("Project.JSON", map.Manifest);
        foreach (string path in new[] { "project.json", ".", "" })
            AssertLocation(Assert.Single(Run(Write(map, Finding with { FilePath = path })).GetProperty("results").EnumerateArray()),
                "Project.JSON", 1, "file");
    }

    [Fact]
    public void RejectsUnmappableOrOutOfScopeFilesInsteadOfDroppingFindings()
    {
        File.WriteAllText(Path.Combine(_repository.FullName, "Other.xaml"), Workflow);
        var map = new SourceMap(_project, _repository.FullName);
        foreach (var path in new[] { @"..\Other.xaml", ".git/config", "drive:Main.xaml" })
            Assert.Throws<InvalidDataException>(() => Write(map, Finding, Finding with { FilePath = path }));
        var missing = Record.Exception(() => Write(map, Finding with { FilePath = "Missing.xaml" }));
        Assert.True(missing is IOException or InvalidDataException);
        var sibling = _repository.CreateSubdirectory("Other");
        Assert.Throws<InvalidDataException>(() => new SourceMap(_project, sibling.FullName));
        Assert.Throws<InvalidDataException>(() => new SourceMap(Main, null));
    }

    [Fact]
    public void RejectsAnIndirectPathEvenWhenTheTargetIsInsideTheProject()
    {
        if (OperatingSystem.IsWindows()) return; // Local policy may forbid link creation.
        File.CreateSymbolicLink(Path.Combine(_project, "Link.xaml"), Main);
        Assert.Throws<InvalidDataException>(() => Single(Finding with { FilePath = "Link.xaml" }));
    }

    [Fact]
    public void EmptyAnalysisRetainsRunAndPolicyMetadata()
    {
        byte[] output = SarifWriter.Write(new AnalyzerReport("Studio.CommandLine.exe", []),
            new SourceMap(_project, null), "Studio defaults");
        var run = Run(output);
        var driver = run.GetProperty("tool").GetProperty("driver");
        Assert.Equal("UiPath Workflow Analyzer", driver.GetProperty("name").GetString());
        Assert.Empty(driver.GetProperty("rules").EnumerateArray());
        Assert.Empty(run.GetProperty("results").EnumerateArray());
        Assert.True(run.GetProperty("originalUriBaseIds").TryGetProperty("SRCROOT", out _));
        var properties = run.GetProperty("properties");
        Assert.Equal("Studio.CommandLine.exe", properties.GetProperty("analyzerSource").GetString());
        Assert.Equal("Studio defaults", properties.GetProperty("effectivePolicy").GetString());
    }

    [Fact]
    public void KeepsEachWorkflowsOwnStatisticsWhenTheRuleIsShared()
    {
        File.WriteAllText(Path.Combine(_project, "Other.xaml"), Workflow);
        var stats = Finding with { Level = "note", Description = "Expand to see details", Recommendation = "Activities: 1" };
        var output = Write(new SourceMap(_project, null), stats,
            stats with { FilePath = "Other.xaml", Recommendation = "Activities: 4" });
        var run = Run(output);
        var results = run.GetProperty("results");
        var rule = run.GetProperty("tool").GetProperty("driver").GetProperty("rules")[0];
        Assert.DoesNotContain("Activities:", rule.GetRawText());
        Assert.Contains("Activities: 1", results[0].GetProperty("message").GetProperty("text").GetString());
        Assert.Contains("Activities: 4", results[1].GetProperty("message").GetProperty("text").GetString());
    }

    [Fact]
    public void IndexesSortedRulesOnceAndUsesTheMostSevereMetadataWithoutChangingResultLevels()
    {
        var high = Finding with
        {
            Level = "error", IdRef = "WriteLine_2",
            DocumentationLink = "https://docs.uipath.com/studio/standalone/latest/user-guide/st-mrd-011"
        };
        var low = Finding with { IdRef = "WriteLine_1", RuleName = "Alternate title" };
        var info = Finding with { RuleId = "ST-ANA-003", Level = "note", FilePath = "project.json",
            RuleName = "", Recommendation = " " };
        var detail = info with { RuleId = "ZZ-001", RuleName = new string('x', 1025), Level = "none" };
        var run = Run(Write(new SourceMap(_project, null), info, high, detail, low));
        var rules = run.GetProperty("tool").GetProperty("driver").GetProperty("rules");
        Assert.Equal(["ST-ANA-003", "ST-MRD-011", "ZZ-001"], rules.EnumerateArray().Select(r => r.GetProperty("id").GetString()));
        Assert.Equal("ST-ANA-003", rules[0].GetProperty("help").GetProperty("text").GetString());
        Assert.Equal("ZZ-001", rules[2].GetProperty("shortDescription").GetProperty("text").GetString());
        Assert.Equal("error", rules[1].GetProperty("defaultConfiguration").GetProperty("level").GetString());
        Assert.Equal(high.RuleName, rules[1].GetProperty("shortDescription").GetProperty("text").GetString());
        Assert.Equal(high.Recommendation, rules[1].GetProperty("help").GetProperty("text").GetString());
        Assert.Equal(high.Recommendation, rules[1].GetProperty("fullDescription").GetProperty("text").GetString());
        Assert.Equal("note", rules[2].GetProperty("defaultConfiguration").GetProperty("level").GetString());
        Assert.Equal(high.DocumentationLink, rules[1].GetProperty("helpUri").GetString());
        var results = run.GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal(["warning", "error", "note", "none"], results.Select(r => r.GetProperty("level").GetString()));
        Assert.Equal("informational", results[3].GetProperty("kind").GetString());
        Assert.All(results, result => Assert.Equal(result.GetProperty("ruleId").GetString(),
            rules[result.GetProperty("ruleIndex").GetInt32()].GetProperty("id").GetString()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("relative.html")]
    [InlineData("http://docs.example.invalid/help")]
    [InlineData("https://docs.example.invalid/help?key=private")]
    [InlineData("https://user:private@docs.example.invalid/help")]
    public void OmitsUnsuitableHelpLinks(string? link)
    {
        var run = Run(Write(new SourceMap(_project, null), Finding with { DocumentationLink = link }));
        var rule = Assert.Single(run.GetProperty("tool").GetProperty("driver").GetProperty("rules").EnumerateArray());
        Assert.False(rule.TryGetProperty("helpUri", out _));
    }

    [Fact]
    public void ActivityFingerprintSurvivesLineMovesChangedWordingAndMissingIdInTheReport()
    {
        var first = Single(Finding with { IdRef = "WriteLine_3" });
        File.WriteAllText(Main, "\n\n" + Workflow);
        var moved = Single(Finding with { DisplayName = "Save & exit", Description = "Reworded.", Level = "error" });
        AssertLocation(first, "Main.xaml", 6, "activity");
        AssertLocation(moved, "Main.xaml", 8, "activity");
        Assert.Equal(Fingerprint(first), Fingerprint(moved));
        Assert.Matches("^[0-9a-f]{64}$", Fingerprint(first));
        var wait = Finding with { DisplayName = "Wait" };
        Assert.Equal(Fingerprint(Single(wait)), Fingerprint(Single(wait with { Description = "Other text" })));
    }

    [Fact]
    public void FingerprintsSeparateRulesFilesActivitiesItemsAndRepeatedOccurrences()
    {
        File.WriteAllText(Path.Combine(_project, "Other.xaml"), Workflow);
        var activity = Finding with { IdRef = "WriteLine_1" };
        var item = Finding with { ItemName = "order", ItemType = "Variable" };
        AnalyzerFinding[] findings =
        [
            activity, activity, activity with { IdRef = "WriteLine_2" }, activity with { RuleId = "ST-NMG-004" },
            activity with { FilePath = "Other.xaml" }, item, item with { ItemName = "customer" },
            item with { ItemType = "Argument" }, Finding, Finding with { Description = "Another issue." }
        ];
        var map = new SourceMap(_project, null);
        byte[] output = Write(map, findings);
        Assert.Equal(output, Write(map, findings.Reverse().ToArray()));
        var results = Run(output).GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal(findings.Length, results.Length);
        Assert.Distinct(results.Select(Fingerprint));
        Assert.Equal(Fingerprint(Single(item)), Fingerprint(Single(item with { Description = "Reworded." })));
    }

    [Theory]
    [InlineData("Sequence_1", "Process")]
    [InlineData(null, "Wait")]
    [InlineData(null, null)]
    public void FixingOneItemLeavesSiblingFingerprintsUnchanged(string? id, string? displayName)
    {
        var item = Finding with
        {
            RuleId = "ST-NMG-001", IdRef = id, DisplayName = displayName, Description = "Check the name.",
            ItemType = "Variable", ItemName = "order"
        };
        var before = Run(Write(new SourceMap(_project, null), item,
            item with { ItemName = "customer" }, item with { ItemType = "Argument" }));
        var results = before.GetProperty("results").EnumerateArray().ToArray();
        Assert.Distinct(results.Select(Fingerprint));
        var order = Assert.Single(results, x =>
            x.GetProperty("properties").GetProperty("itemName").GetString() == "order" &&
            x.GetProperty("properties").GetProperty("itemType").GetString() == "Variable");
        Assert.Equal(Fingerprint(order), Fingerprint(Single(item)));
        var unnamedType = Single(item with { ItemType = null, ItemName = "order{1}" });
        Assert.Contains("(Item order{{1}})", unnamedType.GetProperty("message").GetProperty("text").GetString());
    }

    private JsonElement Single(AnalyzerFinding finding) =>
        Assert.Single(Run(Write(new SourceMap(_project, null), finding)).GetProperty("results").EnumerateArray());

    private static byte[] Write(SourceMap map, params AnalyzerFinding[] findings) =>
        SarifWriter.Write(new AnalyzerReport("uip rpa analyze", findings), map, "Project rules");

    private static JsonElement Run(byte[] output)
    {
        using var report = JsonDocument.Parse(output);
        Assert.Equal("2.1.0", report.RootElement.GetProperty("version").GetString());
        Assert.EndsWith("sarif-schema-2.1.0.json", report.RootElement.GetProperty("$schema").GetString());
        return Assert.Single(report.RootElement.GetProperty("runs").EnumerateArray()).Clone();
    }

    private static string Fingerprint(JsonElement result) =>
        result.GetProperty("partialFingerprints").GetProperty("superActivity/v1").GetString()!;

    private static void AssertLocation(JsonElement result, string uri, int line, string kind)
    {
        var location = Assert.Single(result.GetProperty("locations").EnumerateArray()).GetProperty("physicalLocation");
        var artifact = location.GetProperty("artifactLocation");
        Assert.Equal(uri, artifact.GetProperty("uri").GetString());
        Assert.Equal("SRCROOT", artifact.GetProperty("uriBaseId").GetString());
        Assert.Equal(line, location.GetProperty("region").GetProperty("startLine").GetInt32());
        Assert.Equal(kind, result.GetProperty("properties").GetProperty("locationKind").GetString());
    }

    public void Dispose() => _repository.Delete(true);
}
