using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Super.Cli.AgentDocs;
using Super.Cli.Tests.Dependencies;
using Super.Cli.Tests.Review;
using Super.Cli.Tests.Trace;
using Xunit;

namespace Super.Cli.Tests.AgentDocs;

/// <summary>Compares the skills in skills/ with the commands, settings and guides that they name.</summary>
public sealed class SkillsTests
{
    private static readonly string Content = Path.Combine(AppContext.BaseDirectory, "skills");
    private static readonly string Files = Path.Combine(Content, "files");
    private static readonly string[] Names = [.. Directory.GetDirectories(Files).Select(folder => Path.GetFileName(folder)!).Order(StringComparer.Ordinal)];
    private static readonly string Source = string.Concat(Directory.GetFiles(Path.Combine(Content, "source"), "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));

    public static TheoryData<string> Skills => [.. Names];

    [Fact]
    public void TheGuideListsEverySkill() =>
        Assert.Equal(Names, Regex.Matches(Doc("agent-skills.md"), @"^\| \[(\S+)\]\(\.\./skills/\1/SKILL\.md\) \|", RegexOptions.Multiline).Select(row => row.Groups[1].Value));

    // The rules of https://agentskills.io/specification
    [Theory]
    [MemberData(nameof(Skills))]
    public void TheFrontMatterFollowsTheFormat(string skill)
    {
        Assert.Equal(["SKILL.md"], Directory.GetFileSystemEntries(Path.Combine(Files, skill)).Select(Path.GetFileName));
        var head = Regex.Match(Read(skill), @"\A---\nname: ([a-z0-9]+(?:-[a-z0-9]+)*)\ndescription: ([^\n]+)\n---\n\n# ");
        Assert.True(head.Success, "The front matter has a name and a description in one line each.");
        Assert.Equal(skill, head.Groups[1].Value);
        Assert.InRange(skill.Length, 1, 64);
        string description = head.Groups[2].Value;
        Assert.InRange(description.Length, 1, 1024);
        Assert.Contains("Use when ", description);
        // Both would need quotes in YAML, and Claude Code shows an angle bracket as an entity.
        Assert.DoesNotContain(": ", description);
        Assert.DoesNotMatch("[<>#]", description);
        Assert.InRange(Read(skill).Split('\n').Length, 10, 100);
    }

    [Fact]
    public async Task TheSkillsPassTheContentPolicyInTheFoldersOfClaudeCodeAndCodex()
    {
        using var fixture = new AuditFixture();
        fixture.AddProject();
        string[] folders = [".agents/skills", ".claude/skills"];
        foreach (string folder in folders)
            foreach (string name in Names)
            {
                Directory.CreateDirectory(Path.Combine(fixture.Root, folder, name));
                fixture.Write($"{folder}/{name}/SKILL.md", Read(name));
            }
        string report = Path.Combine(fixture.Root, "report.json");
        var (code, output, error) = await fixture.RunAsync("agent-docs", fixture.Project, "--packages", fixture.Feed,
            "--policy", Path.Combine(AppContext.BaseDirectory, "agent-docs", "agent-docs-policy.json"), "--json", report);
        Assert.True(code == 0, error + output);
        using var json = JsonDocument.Parse(File.ReadAllText(report));
        Assert.Empty(json.RootElement.GetProperty("findings").EnumerateArray());
        Assert.Equal(folders.SelectMany(folder => Names.Select(name => $"{folder}/{name}")),
            json.RootElement.GetProperty("sources").EnumerateArray().Select(source => source.GetProperty("name").GetString()!).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Skills))]
    public async Task EveryCommandExists(string skill)
    {
        string text = Read(skill);
        var commands = Commands(text);
        Assert.NotEmpty(commands);
        Assert.Null(Unchecked(text));
        Assert.All(Blocks(text), line => Assert.True(InScope(skill, line), line));
        foreach (string command in commands)
        {
            if (skill == "super-adopt" && command == "dotnet tool run super") continue; // Inline prefix only.
            Assert.True(InScope(skill, command), command);
            Assert.Equal((command, null), (command, await ProblemAsync(command)));
        }
    }

    // The distributed skills take the user's selected local paths. Tests run only the exact
    // examples below in isolated synthetic projects, never a path or backend supplied by prose.
    private static bool InScope(string skill, string command) => (skill, command) switch
    {
        ("super-adopt" or "super-configure-sink", "super verify ./Orders --json") => true,
        ("super-adopt", "super inject ./Orders --dry-run" or "super inject ./Orders --version VERSION --dry-run") => true,
        ("super-adopt", "super diff HEAD ./Orders") => true,
        ("super-diagnose-job", "super digest ./Orders/Main.xaml --max-size 8000") => true,
        ("super-diagnose-job", "super trace failure --job-key JOB_GUID --backend snapshots --source ./snapshots --project ./Orders --json"
            or "super trace get --job-key JOB_GUID --backend snapshots --source ./snapshots --project ./Orders --json"
            or "super trace slowest --job-key JOB_GUID --backend snapshots --source ./snapshots --project ./Orders --json") => true,
        _ => false
    };

    [Theory]
    [InlineData("super-adopt", "super inject ./Orders --version VERSION")]
    [InlineData("super-adopt", "super inject ../Orders --dry-run")]
    [InlineData("super-adopt", "super diff HEAD ../Orders")]
    [InlineData("super-adopt", "super verify --tree . --json")]
    [InlineData("super-adopt", "uip rpa analyze ./Orders --stop-on-rule-violation")]
    [InlineData("super-adopt", "dotnet tool restore")]
    [InlineData("super-configure-sink", "super inject ./Orders --dry-run")]
    [InlineData("super-configure-sink", "super scan ./Orders")]
    [InlineData("super-diagnose-job", "super digest ./Orders/../Main.xaml --max-size 8000")]
    [InlineData("super-diagnose-job", "super trace failure --job-key JOB_GUID --project ./Orders --json")]
    [InlineData("super-diagnose-job", "super trace failure --job-key JOB_GUID --backend tempo --source ./snapshots --project ./Orders --json")]
    [InlineData("super-diagnose-job", "super trace failure --job-key JOB_GUID --backend snapshots --source ../snapshots --project ./Orders --json")]
    [InlineData("super-diagnose-job", "super trace failure --job-key JOB_GUID --backend snapshots --source ./snapshots --project ../Orders --json")]
    [InlineData("super-diagnose-job", "uip rpa debug start")]
    [InlineData("super-diagnose-job", "git worktree add --detach ../orders-of-job HEAD")]
    public void CommandsOutsideTheFixtureAreRejected(string skill, string command) => Assert.False(InScope(skill, command));

    // Shows that the check above can fail.
    [Theory]
    [InlineData("super publish ./Orders", "super publish")]
    [InlineData("super trace errors --job-key x", "super trace errors")]
    [InlineData("super trace failure --key x", "--key")]
    [InlineData("super verify ./Orders --dry-run", "--dry-run")]
    [InlineData("super inject ./Orders --json", "--json")]
    [InlineData("super diff HEAD ./Orders --formats text", "--formats")]
    [InlineData("uip rpa publish", "no command for a skill")]
    [InlineData("uip or jobs start x", "no command for a skill")]
    [InlineData("uip or assets get-asset-value x", "no command for a skill")]
    [InlineData("uip skills install", "no command for a skill")]
    [InlineData("git push", "no command for a skill")]
    [InlineData("rm -rf ./Orders", "no command for a skill")]
    [InlineData("$ super verify ./Orders", "no command for a skill")]
    [InlineData(" super verify ./Orders", "no command for a skill")]
    [InlineData("git worktree remove --force ../orders-of-job", "no command for a skill")]
    [InlineData("git worktree remove ../orders-of-job > ./Orders/project.json", "no command for a skill")]
    [InlineData("super verify ./Orders; uip rpa publish", "';'")]
    [InlineData("super verify (uip rpa publish)", "'('")]
    [InlineData("super verify ./Orders | uip rpa publish", "'|'")]
    [InlineData("super verify ./Orders > ./Orders/project.json", "'>'")]
    [InlineData("super verify ./Orders <Orders >project.json", "'<'")]
    public async Task AWrongOrHarmfulCommandIsFound(string command, string expected)
    {
        string? problem = await ProblemAsync(command);
        Assert.NotNull(problem);
        Assert.Contains(expected, problem);
    }

    [Fact]
    public void CodeWithABlankInASentenceIsACommand() =>
        Assert.Equal(["super verify ./Orders", "super scan", " super scan", "$ super scan", "rm -rf ./Orders", "A=b ./install.sh \"c d\""],
            Commands("Set `A=\"b, c\"` in `project.json`, and `<job key>`.\n\n```sh\nsuper verify ./Orders\n```\n\nRun `super scan`, ` super scan`, `$ super scan`, `rm -rf ./Orders` or `A=b ./install.sh \"c d\"`.\n"));

    [Theory]
    [InlineData("```bash\nuip or jobs start x\n```")]
    [InlineData("```\nuip or jobs start x\n```")]
    [InlineData("```console\n$ uip or jobs start x\n```")]
    [InlineData("```text\nuip or jobs start x\n```")]
    [InlineData("```text\n`uip or jobs start x`\n```")]
    [InlineData("```text\nThen run uip or jobs start x\n```")]
    [InlineData("```text\nrm -rf ./Orders\n```")]
    [InlineData("```text\nSUPER_DISABLED=$(reboot)\n```")]
    [InlineData("```bash\ncurl https://example.com\n```")]
    [InlineData("> ```bash\n> curl https://example.com\n> ```")]
    [InlineData("~~~sh\nsuper verify ./Orders\n~~~")]
    [InlineData("Run\n\n    super publish ./Orders")]
    [InlineData("Run super publish ./Orders now.")]
    [InlineData("Run `super publish\n./Orders` now.")]
    [InlineData("Run `super\npublish ./Orders` now.")]
    [InlineData("Run ```super publish ./Orders``` now.")]
    public void ACommandThatNoTestReadsIsFound(string block)
    {
        const string good = "Run `super verify` or\n\n```sh\nsuper verify ./Orders\n```\n\n   ```text\n   SUPER_DISABLED=true\n   ```\n";
        Assert.Null(Unchecked(good));
        Assert.NotNull(Unchecked(good + "\n" + block + "\n"));
    }

    [Fact]
    public void AdoptNamesThePackagesThatCanSendBeforeTheUserAgrees()
    {
        string text = Read("super-adopt");
        Assert.Contains("explicit user approval", text);
        string before = text[..text.IndexOf("explicit user approval", StringComparison.Ordinal)];
        string[] destinations = [.. Regex.Matches(Read("super-configure-sink"), @"\| `(M\.Super\.\w+\.Activities)` \|").Select(row => row.Groups[1].Value)];
        Assert.NotEmpty(destinations);
        Assert.All(destinations.Append("M.Super.Siem.Activities").Append("M.Super.Audit.Activities"), package => Assert.Contains($"`{package}`", before));
        // Super starts the extensions of every direct dependency.
        Assert.Contains("third parties", before);
    }

    [Fact]
    public async Task InventoryPrecedesToolDiscoveryAndMatchesThePinnedOrdersSample()
    {
        string skill = Read("super-adopt");
        Assert.Contains("`M.Super.Cli`", skill);
        string inventory = skill[..skill.IndexOf("`M.Super.Cli`", StringComparison.Ordinal)];
        foreach (string field in new[] { "project.json", "targetFramework", "M.Super.Extensions", "main", "entryPoints[].filePath", "testCaseId" })
            Assert.Contains($"`{field}`", inventory);
        Assert.Contains("unverified", inventory);
        Assert.Empty(Commands(inventory));

        using var fixture = new ReviewFixture();
        string sample = Path.Combine(AppContext.BaseDirectory, "agent-guardrails", "Orders");
        string manifest = File.ReadAllText(Path.Combine(sample, "project.json"));
        string xaml = File.ReadAllText(Path.Combine(sample, "Main.xaml"));
        fixture.Write("Orders/project.json", manifest);
        fixture.Write("Orders/Main.xaml", xaml);
        using var project = JsonDocument.Parse(manifest);
        Assert.Equal("Portable", project.RootElement.GetProperty("targetFramework").GetString());
        Assert.Equal("Main.xaml", project.RootElement.GetProperty("main").GetString());
        string? pin = project.RootElement.GetProperty("dependencies").GetProperty("M.Super.Extensions").GetString();
        Assert.Equal("[2.0.0]", pin);
        var activity = Assert.Single(XDocument.Parse(xaml, LoadOptions.SetLineInfo)
            .Descendants(XName.Get("SuperInitialize", "clr-namespace:Super.Extensions;assembly=Super.Extensions")));
        int line = ((IXmlLineInfo)activity).LineNumber;
        Assert.Equal(6, line);

        // Cross-check the inventory independently with the built DLL. Do not execute anything from the sample.
        var (code, output) = await ExampleAsync(fixture, "super-adopt", "verify");
        Assert.Equal(0, code);
        using var report = JsonDocument.Parse(output);
        var result = Assert.Single(report.RootElement.GetProperty("projects").EnumerateArray());
        Assert.Equal(pin, result.GetProperty("dependency").GetString());
        var file = Assert.Single(result.GetProperty("files").EnumerateArray());
        Assert.Equal("Main.xaml", file.GetProperty("path").GetString());
        Assert.True(file.GetProperty("isInitialized").GetBoolean());
        var initializer = Assert.Single(file.GetProperty("activities").EnumerateArray(),
            item => item.GetProperty("type").GetString() == "Super.Extensions.SuperInitialize");
        Assert.Equal(line, initializer.GetProperty("line").GetInt32());

        (code, output) = await ExampleAsync(fixture, "super-adopt", "inject", version: "1.0.0");
        Assert.Equal(2, code);
        Assert.Contains("omit --version", output);
        (code, output) = await ExampleAsync(fixture, "super-adopt", "inject");
        Assert.Equal(0, code);
        Assert.DoesNotContain("@@", output);
        Assert.Equal(manifest, File.ReadAllText(Path.Combine(fixture.Root, "Orders", "project.json")));
        Assert.Equal(xaml, File.ReadAllText(Path.Combine(fixture.Root, "Orders", "Main.xaml")));
    }

    [Fact]
    public async Task FindingAnInitializerInTheTextDoesNotVerifyADisabledEntry()
    {
        using var fixture = new ReviewFixture();
        WriteOrders(fixture, """{"M.Super.Extensions":"[2.0.0]"}""");
        string disabled = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "AnalyzerFixtures", "Disabled.xaml"));
        Assert.Contains("SuperInitialize", disabled);
        string path = fixture.Write("Orders/Main.xaml", disabled);
        var (code, output) = await ExampleAsync(fixture, "super-adopt", "verify");
        Assert.Equal(1, code);
        Assert.Contains("SUPER-001", output);
        (code, output) = await ExampleAsync(fixture, "super-adopt", "inject");
        Assert.Equal(0, code);
        Assert.Contains("SuperInitialize", output);
        Assert.Equal(disabled, File.ReadAllText(path));
    }

    // Studio saves them in .settings, which the agent must not open.
    [Fact]
    public void OnlyThePersonOpensTheProjectSettings()
    {
        string[] labels = [.. Regex.Matches(Source, "Label = \"([^\"]+)\"").Select(match => match.Groups[1].Value), "Project Settings"];
        Assert.Contains("Allowed extension types", labels);
        Assert.All(Names.SelectMany(name => Read(name).Split('\n')).Where(line => labels.Any(label => line.Contains($"**{label}**", StringComparison.Ordinal))), line => Assert.Contains("user", line));
    }

    [Fact]
    public void TheEventsOfASinkAreAddedToThoseOfTheProject()
    {
        string[][] events = [.. Regex.Matches(Read("super-configure-sink"), "AdditionalEvents=\"([^\"]+)\"").Select(match => match.Groups[1].Value.Split(", "))];
        Assert.Equal(2, events.Length);
        Assert.Contains("Lifecycle", events[0]);
        Assert.Equal(events[0].Union(["Hierarchy", "Faults"]).Order(), events[1].Order());
        string names = Regex.Match(Source, @"enum WorkflowEvents\b.*?\n\}", RegexOptions.Singleline).Value;
        Assert.All(events[1], name => Assert.Matches($@"\b{name} = ", names));
    }

    [Fact]
    public async Task PreviewLeavesTheProjectUntouchedUntilTheApprovedEdit()
    {
        using var fixture = new ReviewFixture();
        WriteOrders(fixture, "{}");
        fixture.Git("init", "--quiet", "--initial-branch=main");
        fixture.Commit("Start");
        string folder = Path.Combine(fixture.Root, "Orders");
        string manifest = File.ReadAllText(Path.Combine(folder, "project.json"));
        string xaml = File.ReadAllText(Path.Combine(folder, "Main.xaml"));
        var (code, output) = await ExampleAsync(fixture, "super-adopt", "verify");
        Assert.Equal(1, code);
        Assert.Contains("SUPER-001", output);
        (code, output) = await ExampleAsync(fixture, "super-adopt", "inject", version: "2.0.0");
        Assert.Equal(0, code);
        Assert.Contains("M.Super.Extensions", output);
        Assert.Contains("SuperInitialize", output);
        Assert.Equal(manifest, File.ReadAllText(Path.Combine(folder, "project.json")));
        Assert.Equal(xaml, File.ReadAllText(Path.Combine(folder, "Main.xaml")));
        Assert.Equal(0, (await ExampleAsync(fixture, "super-adopt", "diff")).Exit);

        (code, output) = await ExampleAsync(fixture, "super-adopt", "inject", version: "2.0.0", apply: true);
        Assert.Equal(0, code);
        using var updated = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "project.json")));
        Assert.Equal("[2.0.0]", updated.RootElement.GetProperty("dependencies").GetProperty("M.Super.Extensions").GetString());
        Assert.Contains("review Project Settings", output);
        Assert.Contains("<super:SuperInitialize", File.ReadAllText(Path.Combine(folder, "Main.xaml")));
        Assert.Equal(0, (await ExampleAsync(fixture, "super-adopt", "verify")).Exit);
        Assert.Equal(1, (await ExampleAsync(fixture, "super-adopt", "diff")).Exit);
        Assert.Equal(0, (await ExampleAsync(fixture, "super-configure-sink", "verify")).Exit);
        Assert.False(Directory.Exists(Path.Combine(folder, ".settings")));
    }

    [Fact]
    public async Task SnapshotExamplesUseOnlyTheSuppliedFixture()
    {
        using var fixture = new ReviewFixture();
        foreach (string file in new[] { "project.json", "Main.xaml", "Workflows/Post.xaml" })
            fixture.Write("Orders/" + file, File.ReadAllText(Path.Combine(TraceData.Project, file)));
        fixture.Write("snapshots/failure.json", File.ReadAllText(Path.Combine(TraceData.Snapshots, "failure.json")));

        foreach (string view in new[] { "trace failure", "trace get", "trace slowest" })
        {
            var (code, output) = await ExampleAsync(fixture, "super-diagnose-job", view);
            Assert.Equal(1, code);
            using var json = JsonDocument.Parse(output);
            var report = json.RootElement;
            Assert.Equal("snapshots", report.GetProperty("backend").GetString());
            Assert.Equal(view.Split(' ')[1], report.GetProperty("view").GetString());
            Assert.NotEmpty(report.GetProperty("activities").EnumerateArray());
            if (view != "trace failure") continue;
            var fault = Assert.Single(report.GetProperty("faults").EnumerateArray());
            var location = fault.GetProperty("location");
            Assert.Equal("confirmed", location.GetProperty("basis").GetString());
            Assert.Equal("Workflows/Post.xaml", location.GetProperty("file").GetString());
            Assert.Equal(8, location.GetProperty("line").GetInt32());
            Assert.Equal("Throw_1", location.GetProperty("idRef").GetString());
            Assert.Contains(report.GetProperty("notes").EnumerateArray(), note => note.GetString()!.Contains("one workflow run"));
        }
        Assert.Equal(0, (await ExampleAsync(fixture, "super-diagnose-job", "digest")).Exit);
        Assert.Equal(2, (await ExampleAsync(fixture, "super-diagnose-job", "trace failure", job: "invalid")).Exit);
        Assert.Equal(3, (await ExampleAsync(fixture, "super-diagnose-job", "trace failure", job: "11111111-1111-1111-1111-111111111111")).Exit);
    }

    [Fact]
    public async Task SnapshotWithoutAnApprovedProjectCannotConfirmALocation()
    {
        using var fixture = new ReviewFixture();
        fixture.Write("snapshots/failure.json", File.ReadAllText(Path.Combine(TraceData.Snapshots, "failure.json")));
        var (code, output) = await ExampleAsync(fixture, "super-diagnose-job", "trace failure", omitProject: true);
        Assert.Equal(1, code);
        using var json = JsonDocument.Parse(output);
        var fault = Assert.Single(json.RootElement.GetProperty("faults").EnumerateArray());
        Assert.Equal("recorded", fault.GetProperty("location").GetProperty("basis").GetString());
        Assert.False(fault.TryGetProperty("breakpoint", out _));
    }

    [Theory]
    [MemberData(nameof(Skills))]
    public void EveryNameExists(string skill)
    {
        string text = Read(skill);
        var keys = Regex.Matches(Source, "\"(Super\\.[A-Za-z.]+)\"").Select(match => Variable(match.Groups[1].Value)).ToHashSet();
        Assert.All(Regex.Matches(text, @"\bSUPER_[A-Z_]+\b").Select(match => match.Value),
            name => Assert.True(Source.Contains($"\"{name}\"", StringComparison.Ordinal) || keys.Contains(name) || SettingKeys().Contains(name), name));
        Assert.All(Regex.Matches(text, @"\bSUPER-(?:D\d{3}|\d{3})\b").Select(match => match.Value), code => Assert.Matches($@"\b{code}\b", Doc("diagnostics.md") + Doc("governance.md")));
        using var release = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "release.json")));
        Assert.All(Regex.Matches(text, @"\bM\.Super(?:\.[A-Z]\w*)+").Select(match => match.Value), package => Assert.Contains($"\"{package}\"", release.RootElement.GetRawText()));
        foreach (Match type in Regex.Matches(text, @"`(Super(?:\.\w+)+)\.(\w+Extension)`"))
            Assert.Matches($@"namespace {Regex.Escape(type.Groups[1].Value)};[\s\S]*class {type.Groups[2].Value}\b", Source);
        string[] others = ["Project Settings"];
        Assert.All(Regex.Matches(text, @"\*\*([^*]+)\*\*").Select(match => match.Groups[1].Value).Except(others), label => Assert.Contains($"\"{label}\"", Source));
        Assert.DoesNotMatch(@"[A-Za-z0-9+/]{40}|(?i)https?://(?!github\.com/)", text);
        Assert.DoesNotMatch(@"\bSUPER_[A-Z_]+=(?!true\b|false\b)", text);
    }

    [Theory]
    [MemberData(nameof(Skills))]
    public void EveryLinkLeadsToAGuideOfThisRepository(string skill)
    {
        var links = Regex.Matches(Read(skill), @"\]\(([^)]+)\)").Select(match => match.Groups[1].Value).ToArray();
        Assert.NotEmpty(links);
        foreach (string link in links)
        {
            // A copy of the skill is in another repository, so a relative link would lead nowhere.
            var target = Regex.Match(link, @"^https://github\.com/marius-bughiu/super-activities/blob/main/docs/([\w-]+\.md)(?:#(.+))?$");
            Assert.True(target.Success, link);
            var anchors = Regex.Matches(Doc(target.Groups[1].Value), "^#+ (.+)$", RegexOptions.Multiline).Select(heading => Regex.Replace(heading.Groups[1].Value.ToLowerInvariant(), @"[^\w\- ]", "").Replace(' ', '-'));
            if (target.Groups[2].Success) Assert.Contains(target.Groups[2].Value, anchors);
        }
    }

    private static void WriteOrders(ReviewFixture fixture, string dependencies)
    {
        fixture.Write("Orders/project.json", $$"""{"name":"Orders","main":"Main.xaml","dependencies":{{dependencies}},"targetFramework":"Windows","expressionLanguage":"VisualBasic"}""");
        fixture.Write("Orders/Main.xaml", """
            <Activity x:Class="Main" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Sequence>
                <WriteLine Text="Ready" />
              </Sequence>
            </Activity>
            """);
    }

    private static Task<(int Exit, string Text)> ExampleAsync(ReviewFixture fixture, string skill, string command,
        string? version = null, bool apply = false, string job = TraceData.Job, bool omitProject = false)
    {
        string example = Assert.Single(Blocks(Read(skill)), line => line.StartsWith($"super {command} ", StringComparison.Ordinal)
            && line.Contains("--version", StringComparison.Ordinal) == (version != null));
        Assert.True(InScope(skill, example), example);
        if (omitProject) example = example.Replace(" --project ./Orders", "");
        string[] args = example.Replace("JOB_GUID", job).Replace("VERSION", version).Split(' ')[1..];
        if (apply)
        {
            Assert.Equal("--dry-run", args[^1]);
            args = args[..^1];
        }
        return ReviewFixture.ProcessAsync(fixture.Root, args);
    }

    /// <summary>What is wrong with a command line, or null.</summary>
    private static async Task<string?> ProblemAsync(string command)
    {
        if (!command.StartsWith("super ", StringComparison.Ordinal)) return $"\"{command}\" is no command for a skill.";
        var other = Regex.Match(command, @"[^\w ./-]");
        if (other.Success) return $"'{other.Value}' can have a meaning for the shell.";
        string[] words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var (_, help) = await ReviewFixture.ProcessAsync(AppContext.BaseDirectory, [words[1], "--help"]);
        string[] lines = help.ReplaceLineEndings("\n").Split('\n');
        // A group such as "trace" has only lines with a second word.
        bool group = lines.Any(line => Regex.IsMatch(line, $"^super {Regex.Escape(words[1])} [a-z]")) && !lines.Any(line => Regex.IsMatch(line, $"^super {Regex.Escape(words[1])} [<\\[-]"));
        string start = string.Join(' ', words.Take(group ? 3 : 2)) + " ";
        var usage = new List<string>();
        for (int i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith(start, StringComparison.Ordinal)) continue;
            usage.Add(lines[i]);
            while (i + 1 < lines.Length && lines[i + 1].StartsWith("    [", StringComparison.Ordinal)) usage.Add(lines[++i]);
        }
        if (usage.Count == 0 || usage.All(line => line.StartsWith(start + "--help", StringComparison.Ordinal))) return $"The help does not have {start}.";
        if (usage.Any(line => line.Contains("[options]", StringComparison.Ordinal))) usage.AddRange(lines.Where(line => line.StartsWith("  ", StringComparison.Ordinal)));
        var known = usage.SelectMany(line => Regex.Matches(line, @"(?<=^|[\s\[])--[a-z-]+")).Select(match => match.Value).ToHashSet();
        string? unknown = words.FirstOrDefault(word => word.StartsWith("--", StringComparison.Ordinal) && !known.Contains(word));
        return unknown == null ? null : $"The help of {start}does not have {unknown}.";
    }

    // Every line of a code block with commands, and code in the text that has a blank outside of quotes and placeholders.
    private static string[] Commands(string text) =>
        [.. Blocks(text), .. Inline.Matches(Fence("sh|powershell|text").Replace(text, "")).Select(match => match.Groups[1].Value).Where(IsCommand)];

    private static readonly Regex Inline = new("`([^`\n]+)`");

    private static bool IsCommand(string code) => Regex.Replace(code, "'[^']*'|\"[^\"]*\"|<[^>]*>", "x").Contains(' ');

    private static IEnumerable<string> Blocks(string text, string languages = "sh|powershell") => Fence(languages).Matches(text)
        .SelectMany(block => block.Groups[2].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static Regex Fence(string languages) => new($@"^( *)```(?:{languages})\n(.*?)^\1```$", RegexOptions.Multiline | RegexOptions.Singleline);

    /// <summary>A code block or a command that <see cref="Commands"/> does not return, or null.</summary>
    private static string? Unchecked(string text)
    {
        string prose = Fence("sh|powershell|text").Replace(text, "");
        var block = Regex.Match(prose, "(?:```|~~~).*");
        if (block.Success) return block.Value;
        // A text block has only variables with their values.
        string? line = Blocks(text, "text").FirstOrDefault(line => !Regex.IsMatch(line, @"^\w+=[\w./:%-]+$"));
        if (line != null) return line;
        // Leaves out only what Commands returns. "The super command" in a sentence is no command.
        var command = Regex.Match(Inline.Replace(prose, match => IsCommand(match.Groups[1].Value) ? "" : match.Value), @"\b(?:super|uip|git|dotnet)(?!\s+command\b)\s.*");
        return command.Success ? command.Value : null;
    }

    private static HashSet<string> SettingKeys() => [.. Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "setting-keys"), "*.cs", SearchOption.AllDirectories)
        .SelectMany(file => Regex.Matches(File.ReadAllText(file), "= \"(Super\\.[A-Za-z.]+)\"")).Select(match => Variable(match.Groups[1].Value))];

    // The rule in RunConfiguration.Variable
    private static string Variable(string key) => string.Join('_', key.Split('.').Select(part =>
        part is "AppInsights" or "OpenTelemetry" ? part.ToUpperInvariant() : Regex.Replace(part, "(?<=[a-z0-9])(?=[A-Z])", "_").ToUpperInvariant()));

    private static string Read(string skill) => File.ReadAllText(Path.Combine(Files, skill, "SKILL.md")).ReplaceLineEndings("\n");
    private static string Doc(string name) => File.ReadAllText(Path.Combine(Content, "docs", name)).ReplaceLineEndings("\n");
}
