using System.Activities;
using System.Runtime.Serialization;
using System.Text;
using Newtonsoft.Json.Linq;
using UiPath.Studio.Activities.Api.Settings;
using Xunit;

namespace Super.Testing.Activities.Tests;

public sealed class SnapshotTests : IDisposable
{
    private readonly List<TestJob> _jobs = [];

    private TestJob Job(string starter = "Studio", bool update = false)
    {
        var job = new TestJob(starter);
        if (update) job.Settings[TestingSettingKeys.UpdateSnapshots] = true;
        _jobs.Add(job);
        return job;
    }

    public void Dispose() => _jobs.ForEach(job => job.Dispose());

    private static string Golden(TestJob job, string name, string? text = null)
    {
        string path = Path.Combine(job.Project.FullName, "Snapshots", name);
        if (text != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }
        return path;
    }

    private static (bool Matches, string Diff, bool Updated) Verify(TestJob job, string name, object actual, string[]? ignored = null,
        bool anyOrder = false, string[]? scrub = null, bool strict = false)
    {
        var outputs = job.Run(new VerifySnapshot
        {
            Actual = new InArgument<object>(_ => actual),
            SnapshotName = name,
            IgnoredPaths = new InArgument<IEnumerable<string>>(_ => ignored!),
            IgnoreArrayOrder = anyOrder,
            ScrubPatterns = new InArgument<IEnumerable<string>>(_ => scrub!),
            ThrowOnMismatch = strict
        });
        return ((bool)outputs["Matches"], (string)outputs["Diff"], (bool)outputs["Updated"]);
    }

    [Fact]
    public void AMismatchReturnsADiffAndUpdateModeRewritesTheFile()
    {
        var job = Job();
        string path = Golden(job, "letter.txt", "Dear customer,\nyour total is 10.\nRegards\n");
        const string changed = "Dear customer,\nyour total is 12.\nRegards";
        var result = Verify(job, "letter.txt", changed);
        Assert.Equal((false, "@@ line 1 @@\n  Dear customer,\n- your total is 10.\n+ your total is 12.\n  Regards", false), result);
        Assert.Contains("10", File.ReadAllText(path));
        Assert.Empty(job.Messages);

        job.Settings[TestingSettingKeys.UpdateSnapshots] = "true";
        result = Verify(job, "letter.txt", changed);
        Assert.Equal((true, true), (result.Matches, result.Updated));
        Assert.Contains("- your total is 10.", result.Diff);
        Assert.Equal(Encoding.UTF8.GetBytes(changed + "\n"), File.ReadAllBytes(path));
        var warning = Assert.Single(job.Warnings);
        Assert.Contains("SUPER-D024", warning);
        Assert.Contains("letter.txt", warning);
        Assert.DoesNotContain("total", warning);
        Assert.Equal((true, "", false), Verify(job, "letter.txt", changed));
        // A match must not touch the file.
        Assert.Single(job.Warnings);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void AMissingFileFailsWithAHintAndUpdateModeCreatesIt()
    {
        var job = Job();
        var result = Verify(job, "new/total.json", """{"b":1,"a":[1,{"c":null}]}""");
        Assert.False(result.Matches);
        Assert.Contains("no snapshot new/total.json yet", result.Diff);
        Assert.False(Directory.Exists(Path.Combine(job.Project.FullName, "Snapshots")));
        job.Settings[TestingSettingKeys.UpdateSnapshots] = true;
        Assert.True(Verify(job, "new\\total.json", """{"b":1,"a":[1,{"c":null}]}""").Updated);
        Assert.Equal("{\n  \"b\": 1,\n  \"a\": [\n    1,\n    {\n      \"c\": null\n    }\n  ]\n}\n", File.ReadAllText(Golden(job, "new/total.json")));
    }

    [Theory]
    [InlineData("Orchestrator")]
    [InlineData("Assistant")]
    [InlineData("CommandLine")]
    [InlineData("")]
    public void APublishedProcessNeverChangesAFile(string starter)
    {
        var job = Job(starter, update: true);
        string path = Golden(job, "a.txt", "old");
        Assert.Equal((false, false), Verify(job, "a.txt", "new") is var result ? (result.Matches, result.Updated) : default);
        Assert.Equal("old", File.ReadAllText(path));
        Assert.Contains("Studio did not start this run", Assert.Single(job.Warnings));
    }

    [Fact]
    public void OnlyTheProjectCanTurnTheUpdateOn()
    {
        const string variable = "SUPER_TESTING_UPDATE_SNAPSHOTS";
        var job = Job();
        string path = Golden(job, "a.txt", "old");
        try
        {
            Environment.SetEnvironmentVariable(variable, "true");
            Assert.False(Verify(job, "a.txt", "new").Updated);
            Assert.Contains("SUPER-D013", Assert.Single(job.Warnings));
            job.Settings[TestingSettingKeys.UpdateSnapshots] = true;
            Environment.SetEnvironmentVariable(variable, "false");
            Assert.False(Verify(job, "a.txt", "new").Updated);
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
        Assert.Equal("old", File.ReadAllText(path));
    }

    [Fact]
    public void LineEndsAndEncodingMarksDoNotCount()
    {
        var job = Job();
        File.WriteAllBytes(Golden(job, "a.txt", ""), [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes("Zeile 1\r\nZürich\r\n")]);
        foreach (string text in new[] { "Zeile 1\nZürich", "Zeile 1\r\nZürich\r\n", "Zeile 1\rZürich\n" })
            Assert.Equal((true, "", false), Verify(job, "a.txt", text));
        Assert.False(Verify(job, "a.txt", "Zeile 1\nZürich\n\n").Matches);
        Assert.False(Verify(job, "a.txt", "Zeile 1\nZürich ").Matches);
        File.WriteAllBytes(Golden(job, "a.txt"), [0x5A, 0xFC, 0x72]);
        Assert.Contains("not UTF-8", Assert.Throws<InvalidDataException>(() => Verify(job, "a.txt", "Zür")).Message);
    }

    [Fact]
    public void JsonUsesTheRulesOfCompareJson()
    {
        var job = Job();
        Golden(job, "order.json", """{"id":1,"total":10.0,"lines":["a","b"],"at":"2026-01-01T00:00:00Z"}""");
        Assert.True(Verify(job, "order.json", """{ "at": "2026-01-01T00:00:00Z", "lines": ["a","b"], "total": 10, "id": 1 }""").Matches);
        var changed = JObject.Parse("""{"id":2,"total":10,"lines":["b","a"],"extra":true}""");
        Assert.True(Verify(job, "order.json", changed, ["/id", "$.at", "/extra"], anyOrder: true).Matches);
        Assert.Equal("""
            - /id: 1
            + /id: 2
            - /at: "2026-01-01T00:00:00Z"
            + /extra: true
            """.ReplaceLineEndings("\n"), Verify(job, "order.json", changed, anyOrder: true).Diff);
        Assert.True(Verify(job, "order.json", new Dictionary<string, object> { ["id"] = 1, ["total"] = 10, ["lines"] = new[] { "a", "b" }, ["at"] = "2026-01-01T00:00:00Z" }).Matches);
        Assert.StartsWith("- (document): {", Verify(job, "order.json", "[]").Diff);
    }

    public static TheoryData<object, string> SpecialValues => new()
    {
        { new JValue(0.1234567890123456789012345678m), "0.1234567890123456789012345678" },
        { new JValue(9007199254740993m), "9007199254740993.0" },
        { new JValue(decimal.MaxValue), "79228162514264337593543950335.0" },
        { new JValue(1e28m), "10000000000000000000000000000.0" },
        { new JValue(10.50m), "10.50" },
        { new JValue(0.1F), "0.1" },
        { new JValue(1e300), "1E+300" },
        { new JValue(1e28), "1E+28" },
        { new JValue(1.234567890123456e-15), "1.234567890123456E-15" },
        { new JValue(1e-30), "1E-30" },
        { new JValue(ulong.MaxValue), "18446744073709551615" },
        { new JValue(System.Numerics.BigInteger.Pow(10, 40)), "10000000000000000000000000000000000000000" },
        { new JValue(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1)), "\"2026-01-02T03:04:05.0000001Z\"" },
        { new JValue(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2))), "\"2026-01-02T03:04:05+02:00\"" },
        { new JValue("2026-01-02T03:04:05.000Z"), "\"2026-01-02T03:04:05.000Z\"" },
        { new JValue(new TimeSpan(1, 2, 3)), "\"01:02:03\"" },
        { new JValue(new Guid("00112233-4455-6677-8899-aabbccddeeff")), "\"00112233-4455-6677-8899-aabbccddeeff\"" },
        { new JValue(new byte[] { 1, 2, 3 }), "\"AQID\"" },
        { new JValue(new Uri("https://example.com/a b")), "\"https://example.com/a b\"" },
        { "[9007199254740993.0, 0.12345678901234567891]", "[\n  9007199254740993.0,\n  0.12345678901234567891\n]" },
        { new Dictionary<string, object> { ["id"] = 0.12345678901234567891m }, "{\n  \"id\": 0.12345678901234567891\n}" }
    };

    [Theory, MemberData(nameof(SpecialValues), DisableDiscoveryEnumeration = true)]
    public void AnUnchangedValueMatchesItsOwnSnapshot(object actual, string file)
    {
        var job = Job(update: true);
        Assert.True(Verify(job, "a.json", actual).Updated);
        Assert.Equal(file + "\n", File.ReadAllText(Golden(job, "a.json")));
        Assert.Equal((true, "", false), Verify(job, "a.json", actual));
        Assert.Equal((true, "", false), Verify(job, "a.json", file));
        Assert.Equal((true, "", false), Verify(job, "a.json", actual, anyOrder: true));
    }

    [Theory]
    [InlineData("9007199254740993.0", "9007199254740992.0")]
    [InlineData("0.1234567890123456789012345678", "0.1234567890123456789012345679")]
    public void NumbersThatADoubleCannotTellApartDiffer(string golden, string other)
    {
        var job = Job();
        Golden(job, "a.json", golden);
        Assert.True(Verify(job, "a.json", golden).Matches);
        Assert.Equal($"- (document): {golden}\n+ (document): {other}", Verify(job, "a.json", other).Diff);
        Assert.False(Verify(job, "a.json", new JValue(decimal.Parse(other, System.Globalization.CultureInfo.InvariantCulture))).Matches);
    }

    [Fact]
    public void InvalidJsonIsAnErrorWithoutItsContent()
    {
        var job = Job();
        Golden(job, "a.json", """{"name":"Ada Example" """);
        var error = Assert.Throws<InvalidDataException>(() => Verify(job, "a.json", "{}"));
        Assert.Contains("a.json", error.Message);
        Assert.DoesNotContain("Ada", error.Message);
        Assert.DoesNotContain("Ada", Assert.Throws<ArgumentException>(() => Verify(job, "a.json", "{\"name\":\"Ada\"")).Message);
    }

    [Fact]
    public void ScrubPatternsReplaceChangingText()
    {
        var job = Job();
        string path = Golden(job, "a.txt", "Run 2026-01-01 by Robot 7\nDone");
        string[] patterns = [@"\d{4}-\d{2}-\d{2}", @"Robot \d+$"];
        Assert.True(Verify(job, "a.txt", "Run 2026-12-24 by Robot 12\nDone", scrub: patterns).Matches);
        Assert.False(Verify(job, "a.txt", "Run 2026-12-24 by Robot 12\nDone").Matches);
        job.Settings[TestingSettingKeys.UpdateSnapshots] = true;
        Verify(job, "a.txt", "Run 2026-12-24 by Robot 12\nEnd", scrub: patterns);
        Assert.Equal("Run {scrubbed} by {scrubbed}\nEnd\n", File.ReadAllText(path));
        Assert.Contains("not a valid regular expression", Assert.Throws<ArgumentException>(() => Verify(job, "a.txt", "x", scrub: ["("])).Message);
        Assert.Contains("takes too long",
            Assert.Throws<ArgumentException>(() => Verify(job, "a.txt", new string('a', 40) + "!", scrub: ["^(a|aa)+$"])).Message);
    }

    [Theory]
    [InlineData("ref 1a2B3c4D end", "ref 9z8Y7x6W end", "[A-Za-z0-9]{8}")]
    [InlineData("token abcdefgh1234", "token zyxwvuts9876", @"\w{6,}")]
    [InlineData("id qwertyu 5", "id asdfghj 5", @"\b[a-z]{5,}\b")]
    [InlineData("ref 2026-01-01 1a2B3c4D", "ref 2026-12-24 9z8Y7x6W", @"\d{4}-\d{2}-\d{2}", @"\w{8}")]
    [InlineData("abc", "xbc", "^.")]
    [InlineData("one line", "another", ".*")]
    [InlineData("a{b}c", "a{b}c", "[{}]")]
    public void APatternMayMatchItsOwnReplacement(string first, string second, params string[] patterns)
    {
        var job = Job(update: true);
        Assert.True(Verify(job, "a.txt", first + "\nTotal 1", scrub: patterns).Updated);
        job.Settings.Clear();
        Assert.Equal((true, "", false), Verify(job, "a.txt", first + "\nTotal 1", scrub: patterns));
        Assert.True(Verify(job, "a.txt", second + "\nTotal 1", scrub: patterns).Matches);
    }

    [Fact]
    public void ADiffDoesNotListScrubbedLinesAsChanges()
    {
        var job = Job(update: true);
        string[] patterns = [@"\d{4}-\d{2}-\d{2}", @"\b\w{8}\b"];
        Verify(job, "a.txt", "2026-01-01 1a2B3c4D\nTotal 1", scrub: patterns);
        Assert.Equal("{scrubbed} {scrubbed}\nTotal 1\n", File.ReadAllText(Golden(job, "a.txt")));
        job.Settings.Clear();
        Assert.Equal("@@ line 1 @@\n  {scrubbed} {scrubbed}\n- Total 1\n+ Total 2",
            Verify(job, "a.txt", "2026-12-24 9z8Y7x6W\nTotal 2", scrub: patterns).Diff);
    }

    [Theory]
    [InlineData("Studio", 5)]
    [InlineData("Orchestrator", 3)]
    public void EveryUpdateIsInTheLog(string starter, int warnings)
    {
        var job = Job(starter, update: true);
        var root = new System.Activities.Statements.Sequence();
        for (int i = 0; i < 5; i++)
            root.Activities.Add(new VerifySnapshot { Actual = new InArgument<object>(_ => "x"), SnapshotName = $"f{i}.txt" });
        job.Run(root);
        // The warning about a refused update is the same each time, so it stops after three.
        Assert.Equal(warnings, job.Warnings.Count());
        if (warnings == 5) Assert.All(job.Warnings.Select((text, i) => (text, i)), item => Assert.Contains($"f{item.i}.txt", item.text));
    }

    [Fact]
    public void InputsOfTheOtherKindAreErrors()
    {
        var job = Job();
        Assert.Contains("ScrubPatterns", Assert.Throws<ArgumentException>(() => Verify(job, "a.json", "{}", scrub: ["x"])).Message);
        Assert.Contains("IgnoredPaths", Assert.Throws<ArgumentException>(() => Verify(job, "a.txt", "{}", ["/x"])).Message);
        Assert.Contains("IgnoreArrayOrder", Assert.Throws<ArgumentException>(() => Verify(job, "a.txt", "{}", anyOrder: true)).Message);
        Assert.Contains("must be text", Assert.Throws<ArgumentException>(() => Verify(job, "a.txt", new JObject())).Message);
        Assert.Throws<ArgumentNullException>(() => Verify(job, "a.txt", null!));
    }

    [Theory]
    [InlineData("../a.txt")]
    [InlineData("a/../../b.txt")]
    [InlineData("..\\a.txt")]
    [InlineData("/etc/a.txt")]
    [InlineData("C:\\a.txt")]
    [InlineData("C:a.txt")]
    [InlineData("\\\\server\\a.txt")]
    [InlineData("a.txt:stream")]
    [InlineData("a//b.txt")]
    [InlineData("./a.txt")]
    [InlineData(".. /a.txt")]
    [InlineData("a.txt.")]
    [InlineData("a\u0000b")]
    [InlineData("a*")]
    [InlineData("")]
    public void ANameCannotLeaveTheFolder(string name)
    {
        var job = Job(update: true);
        Assert.Contains("SnapshotName is not valid", Assert.Throws<ArgumentException>(() => Verify(job, name, "x")).Message);
        Assert.Empty(job.Project.GetFileSystemInfos());
        // The same rule holds for the folder.
        if (name.Length == 0) return;
        Assert.NotEmpty(SnapshotFile.ValidateFolder(name));
        job.Settings[TestingSettingKeys.SnapshotFolder] = name;
        Assert.Contains(TestingSettingKeys.SnapshotFolder, Assert.Throws<ArgumentException>(() => Verify(job, "a.txt", "x")).Message);
    }

    [Fact]
    public void AnotherFolderBelowTheProjectIsAllowed()
    {
        var job = Job(update: true);
        job.Settings[TestingSettingKeys.SnapshotFolder] = "Tests/Golden";
        Assert.True(Verify(job, "a.txt", "x").Updated);
        Assert.True(File.Exists(Path.Combine(job.Project.FullName, "Tests", "Golden", "a.txt")));
        Assert.Empty(SnapshotFile.ValidateFolder("Tests/Golden"));
        Assert.Empty(SnapshotFile.ValidateFolder(""));
    }

    [Fact]
    public void ALinkCannotLeadOutOfTheFolder()
    {
        if (OperatingSystem.IsWindows()) return; // Creating a link needs a privilege there.
        var (job, other) = (Job(update: true), Job());
        string secret = Path.Combine(other.Project.FullName, "private.txt");
        File.WriteAllText(secret, "private");
        Directory.CreateDirectory(Path.Combine(job.Project.FullName, "Snapshots"));
        Directory.CreateSymbolicLink(Golden(job, "folder"), other.Project.FullName);
        File.CreateSymbolicLink(Golden(job, "file.txt"), secret);
        foreach (string name in new[] { "folder/private.txt", "folder/new.txt", "file.txt" })
            Assert.Contains("is a link", Assert.Throws<ArgumentException>(() => Verify(job, name, "x")).Message);
        Assert.Equal("private", File.ReadAllText(secret));
        Assert.Single(other.Project.GetFiles());
    }

    [Fact]
    public void ThrowOnMismatchKeepsTheDiffOutOfTheMessage()
    {
        var job = Job();
        Golden(job, "a.txt", "Ada");
        Assert.True(Verify(job, "a.txt", "Ada", strict: true).Matches);
        var error = Assert.Throws<SnapshotMismatchException>(() => Verify(job, "a.txt", "Grace", strict: true));
        Assert.Contains("a.txt", error.Message);
        Assert.DoesNotContain("Ada", error.ToString());
        Assert.DoesNotContain("Grace", error.ToString());
        Assert.Equal("@@ line 1 @@\n- Ada\n+ Grace", error.Diff);
        Assert.Empty(job.Messages);

        // A host persists the workflow while a Catch block holds the exception.
        using var stream = new MemoryStream();
        var serializer = new DataContractSerializer(typeof(SnapshotMismatchException));
        serializer.WriteObject(stream, error);
        stream.Position = 0;
        var copy = (SnapshotMismatchException)serializer.ReadObject(stream)!;
        Assert.Equal((error.Message, error.Diff), (copy.Message, copy.Diff));
    }

    [Fact]
    public void ALongDiffIsCut()
    {
        string left = string.Join('\n', Enumerable.Range(0, 5000).Select(i => "old " + i));
        string right = string.Join('\n', Enumerable.Range(0, 5000).Select(i => "new " + i)) + new string('x', 10_000);
        var lines = TextDiff.Lines(left, right).Split('\n');
        Assert.Equal(201, lines.Length);
        Assert.Equal("(9801 more lines)", lines[^1]);
        Assert.EndsWith(" (cut)", TextDiff.Lines("a", new string('b', 501)).Split('\n')[^1]);
    }

    [Fact]
    public void DistantChangesGetTheirOwnPlace()
    {
        string[] lines = [.. Enumerable.Range(1, 20).Select(i => "line " + i)];
        string before = string.Join('\n', lines);
        lines[4] = "changed";
        lines[15] = "line 16\ninserted";
        Assert.Equal("""
            @@ line 3 @@
              line 3
              line 4
            - line 5
            + changed
              line 6
              line 7
            @@ line 15 @@
              line 15
              line 16
            + inserted
              line 17
              line 18
            """.ReplaceLineEndings("\n"), TextDiff.Lines(before, string.Join('\n', lines)));
        Assert.Equal("@@ line 1 @@\n+ a\n  b", TextDiff.Lines("b", "a\nb"));
        Assert.Equal("@@ line 1 @@\n  a\n- b", TextDiff.Lines("a\nb", "a"));
    }

    [Fact]
    public void AHostWithoutARobotUsesTheCurrentFolder()
    {
        var outputs = WorkflowInvoker.Invoke(new VerifySnapshot { Actual = new InArgument<object>(_ => "x"), SnapshotName = "never-written.txt" });
        Assert.Equal((false, false), (outputs["Matches"], outputs["Updated"]));
    }

    [Fact]
    public void StudioShowsTheUpdateModeAsOff()
    {
        var service = new SettingsService();
        TestingDesignRegistration.Register(service);
        Assert.Equal(["Super.Testing.SnapshotFolder", "Super.Testing.UpdateSnapshots"], service.Settings.Select(one => one.Key));
        Assert.False(Assert.IsType<SingleValueEditorDescription<bool>>(service.Settings[1]).DefaultValue);
        Assert.Equal("Snapshots", Assert.IsType<SingleValueEditorDescription<string>>(service.Settings[0]).DefaultValue);
    }
}
