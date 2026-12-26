using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Cli.AgentDocs;
using Super.Cli.Guard;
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
    private static readonly UipCommands Uip = UipCommands.Load();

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
        var commands = Commands(Read(skill));
        Assert.NotEmpty(commands);
        Assert.All(commands, command => Assert.Matches("^(super|uip|git status)", command));
        foreach (string command in commands.Where(command => !command.StartsWith("git ", StringComparison.Ordinal)))
            Assert.Equal((command, null), (command, await ProblemAsync(command)));
    }

    // Shows that the check above can fail.
    [Theory]
    [InlineData("super publish ./Orders", "super publish")]
    [InlineData("super trace errors --job-key x", "super trace errors")]
    [InlineData("super trace failure --key x", "--key")]
    [InlineData("super verify ./Orders --dry-run", "--dry-run")]
    [InlineData("super inject ./Orders --json", "--json")]
    [InlineData("super diff HEAD ./Orders --formats text", "--formats")]
    [InlineData("uip rpa analyse ./Orders", "")]
    [InlineData("uip rpa publish", "rpa publish")]
    [InlineData("uip or jobs start x", "or jobs start")]
    [InlineData("uip or assets get-asset-value x", "or assets get-asset-value")]
    [InlineData("uip skills install", "skills install")]
    public async Task AWrongOrHarmfulCommandIsFound(string command, string expected) => Assert.Contains(expected, await ProblemAsync(command) ?? "none");

    [Fact]
    public void OnlyThePersonStartsTheDebugger()
    {
        foreach (string name in Names)
        {
            string text = Read(name);
            int at = text.IndexOf("rpa debug", StringComparison.Ordinal);
            if (at < 0) continue;
            string section = text[text.LastIndexOf("\n## ", at, StringComparison.Ordinal)..at];
            Assert.Contains("so the user decides about it and starts it", section);
        }
    }

    [Fact]
    public async Task TheCommandsWorkOnASampleProject()
    {
        using var fixture = new ReviewFixture();
        fixture.Write("Orders/project.json", """{"name":"Orders","main":"Main.xaml","dependencies":{},"targetFramework":"Windows","expressionLanguage":"VisualBasic"}""");
        fixture.Write("Orders/Main.xaml", """
            <Activity x:Class="Main" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Sequence>
                <WriteLine Text="Ready" />
              </Sequence>
            </Activity>
            """);
        fixture.Git("init", "--quiet", "--initial-branch=main");
        fixture.Commit("Start");

        string changed = await RunAsync(fixture.Root, "super-adopt", 1, 0, 0, 0, 1);
        Assert.Contains("SUPER-001", changed);
        Assert.Contains("Added dependency 'M.Super.Extensions'", changed);
        Assert.Contains("<super:SuperInitialize", File.ReadAllText(Path.Combine(fixture.Root, "Orders", "Main.xaml")));
        await RunAsync(fixture.Root, "super-configure-sink", 0, 0);
    }

    [Fact]
    public async Task TheCommandsFindTheCauseOfASampleJob()
    {
        using var fixture = new ReviewFixture();
        foreach (var (from, to) in new[] { (TraceData.Project, "Orders"), (TraceData.Snapshots, "snapshots") })
            foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) fixture.Write(Path.Combine(to, Path.GetRelativePath(from, file)), File.ReadAllText(file));
        string output = await RunAsync(fixture.Root, "super-diagnose-job", 1, 1, 1, 0);
        // The skill names these lines.
        Assert.Matches(@"\n  Basis +confirmed\b", output);
        Assert.Contains("\n  Breakpoint workflowFile=Workflows/Post.xaml,activityIdRef=Throw_1", output);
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
        // Texts of Orchestrator, Studio and the trace report, whose own test is above.
        string[] others = ["Environment Configuration", "Project Settings", "Basis", "Breakpoint"];
        Assert.All(Regex.Matches(text, @"\*\*([^*]+)\*\*").Select(match => match.Groups[1].Value).Except(others), label => Assert.Contains($"\"{label}\"", Source));
        foreach (Match preset in Regex.Matches(text, "SUPER_OPENTELEMETRY_PRESET=(\\w+)")) Assert.Contains($"SUPER_OPENTELEMETRY_PRESET={preset.Groups[1].Value}\n", Doc("opentelemetry-backends.md"));
        Assert.DoesNotMatch(@"[A-Za-z0-9+/]{40}|(?i)https://(?!github\.com/|\w+\.example\.com/)", text);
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

    // Runs the lines of a skill in the order in which it has them.
    private static async Task<string> RunAsync(string folder, string skill, params int[] codes)
    {
        string text = Read(skill);
        string[] lines = [.. Blocks(text).Where(line => line.StartsWith("super ", StringComparison.Ordinal))];
        Assert.Equal(codes.Length, lines.Length);
        string all = "";
        foreach (var (line, expected) in lines.Zip(codes))
        {
            var (code, output) = await ReviewFixture.ProcessAsync(folder, line.Replace("<version>", "2.0.0").Replace("<job key>", TraceData.Job).Split(' ')[1..]);
            Assert.True(code == expected, $"{line}: exit code {code}, expected {expected}. {output}");
            all += output.ReplaceLineEndings("\n");
        }
        return all;
    }

    /// <summary>What is wrong with a command line, or null.</summary>
    private static async Task<string?> ProblemAsync(string command)
    {
        // Quotes and placeholders can hold spaces.
        string[] words = Regex.Replace(command, "'[^']*'|<[^>]*>", "x").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words[0] == "uip")
        {
            var call = Uip.Resolve(words[1..]);
            if (call.Class is CommandClass.Local or CommandClass.Read) return null;
            // The skill gives this command to the user, and a test shows where.
            return call.Path == "rpa debug start" ? null : $"{call.Path} {call.Class} {call.Problem}";
        }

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

    // Every line of a code block with commands, and code in the text that starts like one.
    private static string[] Commands(string text) =>
        [.. Blocks(text), .. Regex.Matches(Regex.Replace(text, "```.*?```", "", RegexOptions.Singleline), "`((?:super|uip|git) [^`]+)`").Select(match => match.Groups[1].Value)];

    private static IEnumerable<string> Blocks(string text) => Regex.Matches(text, @"^( *)```(?:sh|powershell)\n(.*?)^\1```$", RegexOptions.Multiline | RegexOptions.Singleline)
        .SelectMany(block => block.Groups[2].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static HashSet<string> SettingKeys() => [.. Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "setting-keys"), "*.cs", SearchOption.AllDirectories)
        .SelectMany(file => Regex.Matches(File.ReadAllText(file), "= \"(Super\\.[A-Za-z.]+)\"")).Select(match => Variable(match.Groups[1].Value))];

    // The rule in RunConfiguration.Variable
    private static string Variable(string key) => string.Join('_', key.Split('.').Select(part =>
        part is "AppInsights" or "OpenTelemetry" ? part.ToUpperInvariant() : Regex.Replace(part, "(?<=[a-z0-9])(?=[A-Z])", "_").ToUpperInvariant()));

    private static string Read(string skill) => File.ReadAllText(Path.Combine(Files, skill, "SKILL.md")).ReplaceLineEndings("\n");
    private static string Doc(string name) => File.ReadAllText(Path.Combine(Content, "docs", name)).ReplaceLineEndings("\n");
}
