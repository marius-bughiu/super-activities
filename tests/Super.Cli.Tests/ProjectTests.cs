using System.Text;
using System.Text.Json;
using Xunit;

namespace Super.Cli.Tests;

public sealed class ProjectTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Super project ");
    private string Folder => _root.FullName;
    private string Manifest => Path.Combine(Folder, "project.json");
    private string Main => Path.Combine(Folder, "Main.xaml");
    private const string Header = """{"main":"Main.xaml","dependencies":{}}""";
    private const string Workflow = """
        <Sequence xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
            xmlns:d="http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation"
            d:WorkflowViewState.IdRef="Seq_1">
          <WriteLine d:WorkflowViewState.IdRef="Log_7" Text="Keep π private" />
        </Sequence>
        """;

    public ProjectTests()
    {
        File.WriteAllText(Manifest, Header);
        File.WriteAllText(Main, Workflow);
    }

    [Fact]
    public void ConfigurationPrecedesInjectionAndAnAmbiguousLoadLeavesTheProjectUntouched()
    {
        const string load = "<c:LoadConfiguration xmlns:c='clr-namespace:Super.Config.Activities;assembly=Super.Config.Activities' />";
        string source = Workflow.Replace("  <WriteLine", $"  {load}\n  <WriteLine");
        string duplicate = source.Replace(load, load + load);
        File.WriteAllText(Main, duplicate);
        Assert.Contains("Load Configuration", Run(2, "inject", Folder, "--version", "2.0.0").Error);
        Assert.Equal(Header, File.ReadAllText(Manifest));
        Assert.Equal(duplicate, File.ReadAllText(Main));

        File.WriteAllText(Main, source);
        Assert.Contains("Main.xaml(5) SUPER-001 IdRef=Log_7", Run(1, "verify", Folder).Output);
        Run(0, "inject", Folder, "--version", "2.0.0");
        string result = File.ReadAllText(Main);
        Assert.Contains(load, result);
        Assert.True(result.IndexOf(load, StringComparison.Ordinal) < result.IndexOf("SuperInitialize_", StringComparison.Ordinal));
        Run(0, "verify", Folder);
        Assert.Empty(Run(0, "inject", Folder).Output);
        Assert.Equal(result, File.ReadAllText(Main));
    }

    [Fact]
    public void ReportsEntryPointsAndTestsWithSourceLocationsAndPreservesOtherFiles()
    {
        var settings = Path.Combine(_root.CreateSubdirectory(".settings").FullName, "private.json");
        File.WriteAllText(settings, "fixture-secret");
        var test = Path.Combine(_root.CreateSubdirectory("Suite").FullName, "Test.xaml");
        var child = Path.Combine(Folder, "Child.xaml");
        File.WriteAllText(test, Workflow);
        File.WriteAllText(child, "intentionally invalid");
        File.WriteAllText(Manifest, """
            {
              "main": "./Main.xaml",
              "entryPoints": [{"filePath":"Main.xaml"},{"filePath":"Coded.cs"}],
              "designOptions": {"fileInfoCollection":[
                {"testCaseId":"abc","fileName":"Suite\\Test.xaml"},
                {"testCaseId":"xyz","fileName":"Template.xaml","templateType":"TestCase"},
                {"fileName":"Child.xaml"}
              ]}
            }
            """);

        var text = Run(1, "verify", Manifest);
        Assert.Contains("Main.xaml(4) SUPER-001 IdRef=Log_7", text.Output);
        Assert.Contains("Test.xaml(4) SUPER-001 IdRef=Log_7", text.Output);
        Assert.Contains("SUPER-007 Add the SuperCode adapter for the coded entry point Coded.cs.", text.Error);
        var json = Run(1, "verify", Folder, "--json");
        Assert.Empty(json.Error);
        Assert.DoesNotContain("private", json.Output);
        Assert.DoesNotContain("fixture-secret", json.Output);
        using var report = JsonDocument.Parse(json.Output);
        var project = Assert.Single(report.RootElement.GetProperty("projects").EnumerateArray());
        Assert.True(project.GetProperty("settings").GetProperty("hasSettingsFolder").GetBoolean());
        Assert.Equal(3, project.GetProperty("findings").GetArrayLength());
        var files = project.GetProperty("files");
        Assert.Equal(2, files.GetArrayLength());
        Assert.Equal("Suite/Test.xaml", files[1].GetProperty("path").GetString());
        var line = files[1].GetProperty("activities")[1];
        Assert.Equal("Suite/Test.xaml", line.GetProperty("file").GetString());
        Assert.Equal("Log_7", line.GetProperty("idRef").GetString());
        Assert.Equal(4, line.GetProperty("line").GetInt32());

        var preview = Run(0, "inject", Folder, "--version", "2.0.0-rc.2", "--dry-run");
        Assert.Contains("+++ b/Suite/Test.xaml", preview.Output);
        Assert.Contains("--- a/project.json", preview.Output);
        Assert.Contains("[2.0.0-rc.2]", preview.Output);
        Assert.Contains("SuperInitialize_", preview.Output);
        Assert.Contains(".settings", preview.Error);
        Assert.Equal(Workflow, File.ReadAllText(test));
        Assert.DoesNotContain("dependencies", File.ReadAllText(Manifest));

        Run(0, "inject", Folder, "--version", "2.0.0-rc.2");
        Assert.Equal("[2.0.0-rc.2]", ProjectManifest.Parse(File.ReadAllText(Manifest)).Extensions);
        Assert.Equal(File.ReadAllText(Main), File.ReadAllText(test));
        Assert.Equal("intentionally invalid", File.ReadAllText(child));
        Assert.Equal("fixture-secret", File.ReadAllText(settings));
        Assert.Contains("Verified 2", Run(0, "verify", Folder).Output);
        Assert.Empty(Run(0, "inject", Folder).Output);
        Assert.Empty(Run(0, "inject", Folder, "--version", "2.0.0-rc.2").Output);
    }

    [Theory]
    [InlineData("\r")]
    [InlineData("\r\n")]
    [InlineData("\n")]
    public void PreviewShowsOnlyEditedLinesAcrossLineEndings(string newline)
    {
        var source = Workflow.ReplaceLineEndings(newline);
        File.WriteAllText(Main, source);
        var preview = Run(0, "inject", Folder, "--version", "2.0.0", "--dry-run").Output;
        Assert.DoesNotContain('\r', preview.Replace(Environment.NewLine, ""));
        Assert.DoesNotContain("Keep π private", preview);
        Assert.Contains("SuperInitialize_", preview);
        Assert.Equal(source, File.ReadAllText(Main));

        Run(0, "inject", Folder, "--version", "2.0.0");
        var inserted = Assert.Single(File.ReadAllText(Main).Split(newline), line => line.Contains("SuperInitialize_"));
        Assert.Contains("+" + inserted, preview.Split(Environment.NewLine));
    }

    [Theory]
    [InlineData("", 4)]
    [InlineData("\r", 0)]
    [InlineData("\n", 0)]
    [InlineData("\r\n", 0)]
    public void PreviewMarksEachChangedLineWithoutAFinalNewline(string ending, int markers)
    {
        const string sequence = """<Sequence xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" />""";
        File.WriteAllText(Manifest, Header + ending);
        File.WriteAllText(Main, sequence + ending);
        var preview = Run(0, "inject", Folder, "--version", "2.0.0", "--dry-run").Output;
        var lines = preview.Split(Environment.NewLine);
        Assert.Equal(markers, lines.Count(line => line == @"\ No newline at end of file"));
        Assert.Equal(2, lines.Count(line => line == "@@ -1,1 +1,1 @@"));
        Run(0, "inject", Folder, "--version", "2.0.0");
        Assert.EndsWith("}" + ending, File.ReadAllText(Manifest));
        Assert.EndsWith("</Sequence>" + ending, File.ReadAllText(Main));
    }

    [Fact]
    public void MovingAMultilineStartReferenceReportsTheCorrectEmptyRange()
    {
        var source = """
            <Flowchart xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              StartNode="{x:Reference
                first}"
              DisplayName="Start">
              <FlowStep x:Name="first"><WriteLine /></FlowStep>
            </Flowchart>
            """;
        File.WriteAllText(Main, source);
        var preview = Run(0, "inject", Folder, "--version", "2.0.0", "--dry-run").Output;
        Assert.Contains("@@ -3,1 +2,0 @@" + Environment.NewLine + "-    first}\"", preview);
        Assert.Equal(source, File.ReadAllText(Main));
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-8-bom")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    public void PreservesEncodingExistingDependenciesCrLfAndSourceText(string name)
    {
        Encoding encoding = name == "utf-8-bom" ? Encoding.UTF8 :
            name == "utf-8" ? new UTF8Encoding(false) : Encoding.GetEncoding(name);
        string text = """
            {
              "name": "π 🎯",
              "nested": {"dependencies":{}},
              "main": "Main.xaml",
              "dependencies": {
                // Pinned by the project
                "Existing": "[1.2.3]",
              },
              "other": 37
            }
            """.ReplaceLineEndings("\r\n");
        File.WriteAllText(Manifest, text, encoding);
        File.WriteAllText(Main, Workflow.ReplaceLineEndings("\r\n"), encoding);
        Run(0, "inject", Manifest, "--version", "2.3.4");
        string expected = text.Replace("// Pinned", "\"M.Super.Extensions\": \"[2.3.4]\",\r\n    // Pinned");
        Assert.Equal(encoding.GetPreamble().Concat(encoding.GetBytes(expected)), File.ReadAllBytes(Manifest));
        var after = File.ReadAllBytes(Main);
        Assert.True(after.AsSpan().StartsWith(encoding.Preamble));
        string actual = encoding.GetString(after.AsSpan(encoding.Preamble.Length));
        Assert.DoesNotContain("\n", actual.Replace("\r\n", ""));
        Assert.Contains("Keep π private", actual);
        Assert.Empty(Run(0, "inject", Folder).Output);
        Assert.Equal(after, File.ReadAllBytes(Main));
        Assert.False(Directory.Exists(Path.Combine(Folder, ".settings")));
    }

    [Theory]
    [InlineData("2.0.0")]
    [InlineData("[2.0.0]")]
    [InlineData("[1.2.3,2.0.0)")]
    public void ExplicitVersionNeverReplacesAnExistingDependency(string version)
    {
        var manifest = Header.Replace("{}", $$"""{"m.super.extensions":"{{version}}"}""");
        File.WriteAllText(Manifest, manifest);
        Run(2, "inject", Folder, "--version", "2.0.1");
        Assert.Equal(Workflow, File.ReadAllText(Main));
        Run(0, "inject", Folder);
        Assert.Equal(manifest, File.ReadAllText(Manifest));
        Run(0, "verify", Folder);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WindowsLegacyRejectsPreviewAndInjection(bool preview)
    {
        const string manifest = """{"main":"Main.xaml","targetFramework":"Legacy","dependencies":{}}""";
        File.WriteAllText(Manifest, manifest);
        string[] inject = ["inject", Folder, "--version", "2.0.0"];
        var result = Run(2, preview ? [.. inject, "--dry-run"] : inject);
        Assert.Empty(result.Output);
        Assert.Contains(Manifest, result.Error);
        Assert.Contains("Windows-Legacy", result.Error);
        Assert.Equal(manifest, File.ReadAllText(Manifest));
        Assert.Equal(Workflow, File.ReadAllText(Main));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WindowsLegacyIsAFindingEvenAfterInjection(bool initialized)
    {
        File.WriteAllText(Manifest, initialized
            ? """{"main":"Main.xaml","targetFramework":"Legacy","dependencies":{"M.Super.Extensions":"[2.0.0]"}}"""
            : """{"main":"Main.xaml","targetFramework":"Legacy"}""");
        if (initialized) File.WriteAllText(Main, XamlWorkflow.Parse("Main.xaml", Workflow).Inject());
        var manifest = File.ReadAllBytes(Manifest);
        var workflow = File.ReadAllBytes(Main);

        var text = Run(1, "verify", Folder).Output;
        using var report = JsonDocument.Parse(Run(1, "verify", Folder, "--json").Output);
        var finding = Assert.Single(report.RootElement.GetProperty("projects")[0].GetProperty("findings").EnumerateArray());
        Assert.Equal("unsupported-target", finding.GetProperty("code").GetString());
        Assert.Equal("project.json", finding.GetProperty("file").GetString());
        string message = finding.GetProperty("message").GetString()!;
        Assert.Contains("Windows-Legacy", message);
        Assert.Contains("Studio", message);
        Assert.Contains(message, text);
        Assert.Contains(message, Run(2, "inject", Folder, "--dry-run").Error);
        Assert.Contains(message, Run(2, "inject", Folder).Error);
        Assert.Equal(manifest, File.ReadAllBytes(Manifest));
        Assert.Equal(workflow, File.ReadAllBytes(Main));
    }

    [Fact]
    public void WindowsLegacyStillReportsIncompatiblePinsWithoutReadingTheWorkflow()
    {
        const string manifest = """
            {"main":"Missing.xaml","targetFramework":"Legacy","dependencies":{
                "M.Super.AppInsights.Activities":"[1.0.1]","M.Super.Extensions":"[2.0.0]"}}
            """;
        File.WriteAllText(Manifest, manifest);

        using var report = JsonDocument.Parse(Run(1, "verify", Folder, "--json").Output);
        var findings = report.RootElement.GetProperty("projects")[0].GetProperty("findings").EnumerateArray();
        Assert.Equal(["unsupported-target", "incompatible-dependency"], findings.Select(f => f.GetProperty("code").GetString()));
        Assert.Contains("Windows-Legacy", Run(2, "inject", Folder, "--dry-run").Error);
        Assert.Contains("Windows-Legacy", Run(2, "inject", Folder).Error);
        Assert.Equal(manifest, File.ReadAllText(Manifest));
    }

    [Theory]
    [InlineData("Windows", "net6.0")]
    [InlineData("Windows", "net8.0")]
    [InlineData("Windows", "net10.0")]
    [InlineData("Portable", "net6.0")]
    [InlineData("Portable", "net8.0")]
    [InlineData("Portable", "net10.0")]
    [InlineData(null, null)]
    public void SupportedOrOmittedTargetsStillPreviewInjectAndVerify(string? target, string? framework)
    {
        string manifest = target == null
            ? """{"main":"Main.xaml","studioVersion":"20.10.0"}"""
            : $$"""{"main":"Main.xaml","targetFramework":"{{target}}","dotNetVersion":"{{framework}}"}""";
        File.WriteAllText(Manifest, manifest);
        Assert.Contains("+++ b/Main.xaml", Run(0, "inject", Folder, "--version", "2.0.0", "--dry-run").Output);
        Assert.Equal(manifest, File.ReadAllText(Manifest));
        Run(0, "inject", Folder, "--version", "2.0.0");
        Run(0, "verify", Folder);
        Assert.Empty(Run(0, "inject", Folder).Output);
    }

    [Fact]
    public void LegacyAppInsightsCanKeepItsCompatibleRuntime()
    {
        const string manifest = """{"main":"Main.xaml","dependencies":{"M.Super.AppInsights.Activities":"[1.0.1]"}}""";
        File.WriteAllText(Manifest, manifest);
        Assert.Contains("Add a direct M.Super.Extensions", Run(1, "verify", Folder).Output);
        Assert.Contains("M.Super.AppInsights.Activities", Run(2, "inject", Folder, "--version", "2.0.0-preview.1").Error);
        Assert.Equal(manifest, File.ReadAllText(Manifest));
        Assert.Equal(Workflow, File.ReadAllText(Main));

        Run(0, "inject", Folder, "--version", "1.0.1");
        var updated = ProjectManifest.Parse(File.ReadAllText(Manifest));
        Assert.Equal("[1.0.1]", updated.Extensions);
        Assert.Equal("[1.0.1]", updated.AppInsights);
        Run(0, "verify", Folder);
    }

    [Theory]
    [InlineData("[1.0.1]", "[2.0.0]")]
    [InlineData("1.0.1", "2.1.0-RC.1")]
    public void LegacyAppInsightsWithV2IsAFindingEvenAfterInitialization(string insights, string extensions)
    {
        File.WriteAllText(Manifest, Header.Replace("{}", $$"""
            {"m.SUPER.Extensions":"{{extensions}}","m.super.AppInsights.activities":"{{insights}}"}
            """));
        File.WriteAllText(Main, XamlWorkflow.Parse("Main.xaml", Workflow).Inject());
        var manifest = File.ReadAllBytes(Manifest);
        var workflow = File.ReadAllBytes(Main);

        var text = Run(1, "verify", Folder).Output;
        using var report = JsonDocument.Parse(Run(1, "verify", Folder, "--json").Output);
        var finding = Assert.Single(report.RootElement.GetProperty("projects")[0].GetProperty("findings").EnumerateArray());
        Assert.Equal("incompatible-dependency", finding.GetProperty("code").GetString());
        Assert.Equal("project.json", finding.GetProperty("file").GetString());
        string message = finding.GetProperty("message").GetString()!;
        Assert.Contains("M.Super.AppInsights.Activities 1.0.1", message);
        Assert.Contains("M.Super.Extensions 2", message);
        Assert.Contains("Studio", message);
        Assert.Contains("M.Super.Extensions 1.0.1", message);
        Assert.Contains(message, text);
        Assert.Contains(message, Run(2, "inject", Folder, "--dry-run").Error);
        Assert.Contains(message, Run(2, "inject", Folder).Error);
        Assert.Equal(manifest, File.ReadAllBytes(Manifest));
        Assert.Equal(workflow, File.ReadAllBytes(Main));
    }

    [Theory]
    [InlineData("M.Super.AppInsights.Activities", "[1.0.1]", "1.0.1")]
    [InlineData("M.Super.AppInsights.Activities", "[2.0.0]", "[2.0.0]")]
    [InlineData("M.Super.AppInsights.Activities", "[1.0.1,2.1.0)", "[2.0.0]")]
    [InlineData("M.Super.AppInsights.Activities", "[1.0.1]", "[2.0.0,3.0.0)")]
    [InlineData("M.Super.AppInsights.Activities", "[1.0.1]", "2.*")]
    [InlineData("M.Super.AppInsights.Activities", "[1.0.1]", "20.0.0")]
    [InlineData("Super.AppInsights.Activities", "[1.0.1]", "[2.0.0]")]
    public void CompatibleOrUnresolvedDependenciesStayUnchanged(string id, string insights, string extensions)
    {
        var manifest = Header.Replace("{}", $$"""{"{{id}}":"{{insights}}","M.Super.Extensions":"{{extensions}}"}""");
        File.WriteAllText(Manifest, manifest);
        Run(0, "inject", Folder);
        Assert.Equal(manifest, File.ReadAllText(Manifest));
        Run(0, "verify", Folder);
    }

    [Fact]
    public void DependencyOnlyRepairLeavesInitializedSourceIntact()
    {
        var ready = XamlWorkflow.Parse("Main.xaml", Workflow).Inject();
        File.WriteAllText(Main, ready);
        var result = Run(1, "verify", Folder);
        Assert.Contains("dependency", result.Output);
        Assert.DoesNotContain("SUPER-001", result.Output);
        Run(2, "inject", Folder);
        Run(0, "inject", Folder, "--version", "2.0.0");
        Assert.Equal(ready, File.ReadAllText(Main));
    }

    [Theory]
    [InlineData("""{"designOptions":{"outputType":"Library"}}""", "Skipped Library")]
    [InlineData("""{"targetFramework":"Legacy","designOptions":{"outputType":"Library"}}""", "Skipped Library")]
    [InlineData("""{"main":"Code.cs"}""", "SUPER-007")]
    [InlineData("""{"main":"Code.cs","dependencies":{"M.Super.AppInsights.Activities":"[1.0.1]"}}""", "SUPER-007")]
    public void ProjectsWithoutApplicableWorkflowsAreLeftAlone(string manifest, string reason)
    {
        File.WriteAllText(Manifest, manifest);
        Assert.Contains(reason, Run(0, "inject", Folder).Error);
        Assert.Contains(reason, Run(0, "inject", Folder, "--version", "2.0.0").Error);
        Assert.Contains(reason, Run(0, "verify", Folder).Error);
        Assert.Equal(manifest, File.ReadAllText(Manifest));
        Assert.Equal(Workflow, File.ReadAllText(Main));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"main":"Main.xaml","entryPoints":[{}]}""")]
    [InlineData("""{"main":"Main.xaml","entryPoints":{}}""")]
    [InlineData("""{"main":"Main.xaml","main":"Main.xaml"}""")]
    [InlineData("""{"main":"Main.xaml","dependencies":[]}""")]
    [InlineData("""{"main":"Main.xaml","dependencies":{"M.Super.Extensions":false}}""")]
    [InlineData("""{"main":"Main.xaml","dependencies":{"M.Super.Extensions":"2","m.super.extensions":"3"}}""")]
    [InlineData("""{"main":"Main.xaml","dependencies":{"M.Super.AppInsights.Activities":false}}""")]
    [InlineData("""{"main":"Main.xaml","dependencies":{"M.Super.AppInsights.Activities":"2","m.super.appinsights.activities":"[1.0.1]"}}""")]
    [InlineData("""{"main":"Main.xaml","entryPoints":[{"filePath":"MAIN.xaml"}]}""")]
    [InlineData("""{"main":"C:\\Main.xaml"}""")]
    [InlineData("""{"main":"../Main.xaml"}""")]
    [InlineData("""{"main":"./sub/../../Main.xaml"}""")]
    [InlineData("""{"main":"/Main.xaml"}""")]
    [InlineData("""{"main":".git/config.xaml"}""")]
    [InlineData("""{"main":"invalid. /Main.xaml"}""")]
    [InlineData("""{"main":"Missing.xaml"}""")]
    [InlineData("""{"main":"Main.txt"}""")]
    [InlineData("""{"main":"Main.xaml","value":fixture-secret}""")]
    public void InvalidManifestNeverWritesOrReportsPropertyValues(string manifest)
    {
        File.WriteAllText(Manifest, manifest);
        var error = Run(2, "verify", Folder, "--json");
        Assert.DoesNotContain("fixture-secret", error.Output);
        using var report = JsonDocument.Parse(error.Output);
        Assert.True(report.RootElement.TryGetProperty("error", out _));
        Assert.Empty(report.RootElement.GetProperty("projects").EnumerateArray());
        Run(2, "inject", Folder, "--version", "2.0.0");
        Assert.Equal(manifest, File.ReadAllText(Manifest));
        Assert.Equal(Workflow, File.ReadAllText(Main));
    }

    [Fact]
    public void AFailureInTheLastWorkflowKeepsTheWholeProjectUntouched()
    {
        string manifest = """{"main":"Main.xaml","entryPoints":[{"filePath":"Z.xaml"}]}""";
        File.WriteAllText(Manifest, manifest);
        File.WriteAllText(Path.Combine(Folder, "Z.xaml"), "<sensitive-value");
        var result = Run(2, "inject", Folder, "--version", "2.0.0");
        Assert.Contains("Z.xaml", result.Error);
        Assert.DoesNotContain("sensitive-value", result.Error);
        Assert.Equal(Workflow, File.ReadAllText(Main));
        Assert.Equal(manifest, File.ReadAllText(Manifest));
    }

    [Fact]
    public void ChangeAfterPlanningIsPreservedAndEarlierEditsAreUndone()
    {
        var batch = Assert.Single(Batch.Plan(Options.Parse(["inject", Folder, "--version", "2.0.0"])));
        File.WriteAllText(Main, "concurrent edit");
        Assert.Throws<InvalidDataException>(() => batch.Apply(false, TextWriter.Null));
        Assert.Equal("concurrent edit", File.ReadAllText(Main));
        Assert.Equal(Header, File.ReadAllText(Manifest));
        Assert.Empty(Directory.GetFiles(Folder, "*.tmp"));
    }

    [Fact]
    public void ConflictingPlansAreRejectedBeforeAnyWrite()
    {
        var first = UiProject.Inspect(Folder, true, "2.0.0");
        var second = UiProject.Inspect(Folder, true, "2.1.0");
        var error = Assert.Throws<InvalidDataException>(() => new Batch(Folder, null, [first, second]));
        Assert.Contains(Manifest, error.Message);
        Assert.Equal(Header, File.ReadAllText(Manifest));
        Assert.Equal(Workflow, File.ReadAllText(Main));
    }

    [Theory]
    [InlineData("utf-8", '界')]
    [InlineData("utf-16", 'x')]
    public void BatchChecksTheReadLimitIncludingThePreamble(string charset, char padding)
    {
        var encoding = Encoding.GetEncoding(charset);
        File.WriteAllText(Main, Workflow, encoding);
        var project = UiProject.Inspect(Folder, true, "2.0.0");
        int index = project.Changes.FindIndex(change => change.Source.Path == Main);
        var edit = project.Changes[index];
        // Pad the proposed edit to test the byte boundary without parsing a 32 MiB fixture.
        string prefix = edit.Updated + "<!--";
        int remaining = SourceFile.MaxBytes - encoding.GetPreamble().Length - encoding.GetByteCount(prefix + "-->");
        int width = encoding.GetByteCount(padding.ToString());
        string full = prefix + new string(padding, remaining / width) + new string(' ', remaining % width) + "-->";
        project.Changes[index] = edit with { Updated = full };
        Assert.Equal(2, new Batch(Folder, null, [project]).Changes.Length);
        project.Changes[index] = edit with { Updated = full + " " };
        var error = Assert.Throws<InvalidDataException>(() => new Batch(Folder, null, [project]));
        Assert.Contains("32 MiB", error.Message);
        Assert.Contains("Main.xaml", error.Message);
        Assert.Equal(Header, File.ReadAllText(Manifest));
        Assert.Equal(Workflow, File.ReadAllText(Main));
    }

    [Fact]
    public void RollbackContinuesAfterAConcurrentEditAndReportsTheConflict()
    {
        string last = Path.Combine(Folder, "Last.xaml");
        File.WriteAllText(last, Workflow);
        var plan = UiProject.Inspect(Folder, true, "2.0.0");
        var final = new Change(SourceFile.Read(last), "never written");
        IEnumerable<Change> Edits()
        {
            foreach (var change in plan.Changes) yield return change;
            Assert.NotEqual(Header, File.ReadAllText(Manifest));
            Assert.NotEqual(Workflow, File.ReadAllText(Main));
            File.WriteAllText(Main, "concurrent edit");
            File.WriteAllText(last, "another edit");
            yield return final;
        }

        var error = Assert.Throws<InvalidDataException>(() => Change.Apply(Edits()));
        Assert.Contains("rollback was incomplete", error.Message);
        Assert.Contains(Main, error.Message);
        Assert.DoesNotContain(Manifest, error.Message);
        Assert.Equal(Header, File.ReadAllText(Manifest));
        Assert.Equal("concurrent edit", File.ReadAllText(Main));
        Assert.Equal("another edit", File.ReadAllText(last));
        Assert.Empty(Directory.GetFiles(Folder, "*.tmp"));
    }

    [Fact]
    public void RejectsUnknownEncodingsAndLinkTargets()
    {
        File.WriteAllBytes(Main, [0x81, 0x82, 0x83]);
        Assert.Contains("encoding", Run(2, "inject", Folder, "--version", "2.0.0").Error);
        if (OperatingSystem.IsWindows()) return; // Local policy may forbid link creation.
        File.Delete(Main);
        File.CreateSymbolicLink(Main, Manifest);
        Assert.Contains("Symbolic", Run(2, "verify", Folder).Error);
        Assert.Equal(Header, File.ReadAllText(Manifest));
    }

    // UiPath keeps projects in Documents, and OneDrive often keeps this folder in the cloud.
    [Fact]
    public void AFileInTheCloudIsNoLink()
    {
        if (!OperatingSystem.IsWindows()) return;
        CloudFile.Mark(Main);
        string error = Run(2, "verify", Folder).Error;
        Assert.DoesNotContain("Symbolic", error);
        Assert.NotEmpty(error);
    }

    [Fact]
    public void AProjectCannotWriteACommandIntoTheLogOfAPipeline()
    {
        const string name = "a##vso[task.complete result=Succeeded].xaml";
        File.Delete(Main);
        File.WriteAllText(Path.Combine(Folder, name), Workflow.Replace("Log_7", "Log_7&#10;::error::x"));
        File.WriteAllText(Manifest, Header.Replace("Main.xaml", name));
        string finding = Run(1, "verify", Folder).Output;
        Assert.Contains("a#\\u{23}vso[", finding);
        Assert.Contains("IdRef=Log_7\u21B5:\\u{3A}error:\\u{3A}x", finding);
        File.WriteAllText(Path.Combine(Folder, name), "no XAML");
        Assert.Contains("a#\\u{23}vso[", Run(2, "verify", Folder).Error);
    }

    [Fact]
    public void HelpAndUsageAreDistinctFromVerificationFailures()
    {
        Assert.Contains("super verify", Run(0, "--help").Output);
        Assert.Contains("super inject", Run(0, "inject", "--help").Output);
        Run(2);
        Run(2, "verify", "--json");
        Run(2, "verify", Folder, "--json", "--json");
        Run(2, "verify", Folder, "--dry-run");
        Run(2, "inject", Folder, "--json");
        Run(2, "inject", Folder, "--branch", "feature");
        Run(2, "inject", Folder, "--version");
        Run(2, "inject", Folder, "--tree", Folder);
        foreach (var version in new[] { "01.2.3", "2.3", "[2.3.4]", "1.2.3-rc.", "*", "2.0.1+build", "1.0.0\n",
            "1.0.0-rc.001", "99999999999999.0.0" })
            Run(2, "inject", Folder, "--version", version);
        Assert.Equal(Header, File.ReadAllText(Manifest));
    }

    private static (string Output, string Error) Run(int expected, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var result = Program.Run(args, output, error);
        Assert.True(expected == result, $"Exit {result}, expected {expected}. {error} {output}");
        return (output.ToString(), error.ToString());
    }

    public void Dispose() => _root.Delete(true);
}
