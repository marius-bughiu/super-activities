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
        Assert.Null(Unchecked(Read(skill)));
        foreach (string command in commands) Assert.Equal((command, null), (command, await ProblemAsync(command)));
    }

    // Shows that the check above can fail.
    [Theory]
    [InlineData("super publish ./Orders", "super publish")]
    [InlineData("super trace errors --job-key x", "super trace errors")]
    [InlineData("super trace failure --key x", "--key")]
    [InlineData("super verify ./Orders --dry-run", "--dry-run")]
    [InlineData("super inject ./Orders --json", "--json")]
    [InlineData("super diff HEAD ./Orders --formats text", "--formats")]
    [InlineData("uip rpa analyse ./Orders", "The table of known commands does not")]
    [InlineData("uip rpa publish", "rpa publish")]
    [InlineData("uip or jobs start x", "or jobs start")]
    [InlineData("uip or assets get-asset-value x", "or assets get-asset-value")]
    [InlineData("uip skills install", "skills install")]
    [InlineData("git push", "no command for a skill")]
    [InlineData("rm -rf ./Orders", "no command for a skill")]
    [InlineData("$ super verify ./Orders", "no command for a skill")]
    [InlineData(" super verify ./Orders", "no command for a skill")]
    [InlineData("git worktree remove --force ../orders-of-job", "no command for a skill")]
    [InlineData("git worktree remove ../orders-of-job > ./Orders/project.json", "no command for a skill")]
    [InlineData("super verify ./Orders; uip rpa publish", "';'")]
    [InlineData("super verify (uip rpa publish)", "'('")]
    [InlineData("super verify ./Orders | uip rpa publish", "'|'")]
    [InlineData("uip rpa analyze ./Orders > ./Orders/project.json", "'>'")]
    [InlineData("uip rpa analyze ./Orders <Orders >project.json", "'<'")]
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
        string before = text[..text.IndexOf("Continue when they agree", StringComparison.Ordinal)];
        string[] destinations = [.. Regex.Matches(Read("super-configure-sink"), @"\| `(M\.Super\.\w+\.Activities)` \|").Select(row => row.Groups[1].Value)];
        Assert.NotEmpty(destinations);
        Assert.All(destinations.Append("M.Super.Siem.Activities").Append("M.Super.Audit.Activities"), package => Assert.Contains($"`{package}`", before));
        // Super starts the extensions of every direct dependency.
        Assert.Contains("A package that is not from Super can have such an extension too.", before);
    }

    // The command stops if the project has another version, so the skill has to say what to do before the preview.
    [Fact]
    public async Task AdoptKeepsTheVersionThatAProjectHas()
    {
        string text = Read("super-adopt"), preview = Assert.Single(Blocks(text), line => line.EndsWith(" --dry-run", StringComparison.Ordinal));
        using var fixture = new ReviewFixture();
        WriteOrders(fixture, """{"M.Super.Extensions":"[1.9.0]"}""");
        var (code, output) = await ReviewFixture.ProcessAsync(fixture.Root, preview.Replace("<version>", "2.0.0").Split(' ')[1..]);
        Assert.Equal(2, code);
        Assert.Contains("omit --version", output);
        Assert.InRange(text.IndexOf("Leave `--version` out", StringComparison.Ordinal), 0, text.IndexOf(preview, StringComparison.Ordinal));
        (code, _) = await ReviewFixture.ProcessAsync(fixture.Root, preview.Replace(" --version <version>", "").Split(' ')[1..]);
        Assert.Equal(0, code);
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
    public void OnlyThePersonStartsTheDebugger()
    {
        foreach (string name in Names)
        {
            string text = Read(name);
            foreach (Match use in Regex.Matches(text, "rpa debug"))
                Assert.Contains("so the user decides about it and starts it", text[text.LastIndexOf("\n## ", use.Index, StringComparison.Ordinal)..use.Index]);
        }
    }

    [Fact]
    public async Task TheCommandsWorkOnASampleProject()
    {
        using var fixture = new ReviewFixture();
        WriteOrders(fixture, "{}");
        fixture.Git("init", "--quiet", "--initial-branch=main");
        fixture.Commit("Start");

        string changed = await RunAsync(fixture.Root, "super-adopt", 1, 0, 0, 0, 1);
        Assert.Contains("SUPER-001", changed);
        Assert.Contains("Added dependency 'M.Super.Extensions'", changed);
        // One of the printed steps is for the user, because the agent must not open .settings.
        Assert.Contains("review Project Settings", changed);
        Assert.Contains("Do the manual steps that it prints, except for the project settings.", Read("super-adopt"));
        Assert.Contains("<super:SuperInitialize", File.ReadAllText(Path.Combine(fixture.Root, "Orders", "Main.xaml")));
        await RunAsync(fixture.Root, "super-configure-sink", 0, 0);
    }

    [Fact]
    public async Task TheCommandsFindTheCauseOfASampleJob()
    {
        using var fixture = new ReviewFixture();
        string repository = Path.Combine(fixture.Root, "repository"), skill = Read("super-diagnose-job");
        void Copy(string from, string to)
        {
            foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) fixture.Write(Path.Combine(repository, to, Path.GetRelativePath(from, file)), File.ReadAllText(file));
        }
        Copy(TraceData.Project, "Orders");
        ReviewFixture.GitIn(repository, "init", "--quiet", "--initial-branch=main");
        ReviewFixture.GitIn(repository, "add", "--all");
        ReviewFixture.GitIn(repository, "commit", "--quiet", "--message", "Version of the job");
        ReviewFixture.GitIn(repository, "tag", "v1");
        // The user goes on working, so only the version of the job has the activity.
        string post = Path.Combine(repository, "Orders", "Workflows", "Post.xaml"), work = File.ReadAllText(post).Replace("Throw_1", "Throw_9");
        File.WriteAllText(post, work);
        Copy(TraceData.Snapshots, "snapshots");

        // The folder with the version of the job is there for every command, also for the one that the user starts.
        string[] lines = [.. Blocks(skill)];
        Assert.StartsWith("git worktree add ", lines[0]);
        Assert.StartsWith("git worktree remove ", lines[^1]);
        ReviewFixture.GitIn(repository, lines[0].Replace("<tag or commit>", "v1").Split(' ')[1..]);
        Assert.Equal(("main", work), (ReviewFixture.GitIn(repository, "branch", "--show-current"), File.ReadAllText(post)));

        // The user can have another backend, and the options in the commands win over the variables.
        Assert.InRange(skill.IndexOf("The commands below read snapshots of the project `./Orders`.", StringComparison.Ordinal), 0, skill.IndexOf("super trace ", StringComparison.Ordinal));
        string output = await RunAsync(repository, "super-diagnose-job", 1, 1, 1, 0);
        // The skill names this line and, for the debugger, the one with the breakpoint.
        Assert.Matches(@"\n  Basis +confirmed\b", output);
        // Exit code 1 is about a workflow run, and the skill must say so as the command does.
        Assert.Contains("A snapshot describes one workflow run.", output);
        Assert.Matches(@"With `snapshots`, 1 only means that one workflow run of the job failed\.[\s\S]*Ask the user for the state of the job in Orchestrator", skill);

        // The debugger gets the breakpoint of the output and the same version. Its two files are relative to the project folder.
        var debug = Regex.Match(Assert.Single(lines, line => line.StartsWith("uip ", StringComparison.Ordinal)),
            "^uip rpa debug start --project-dir (.+) --file-path (.+) --breakpoints '(workflowFile=(.+),activityIdRef=(.+))'$");
        Assert.True(debug.Success);
        Assert.Contains($"\n  Breakpoint {debug.Groups[3].Value}\n", output);
        string project = Path.Combine(repository, debug.Groups[1].Value);
        Assert.True(File.Exists(Path.Combine(project, debug.Groups[2].Value)));
        Assert.Contains($"IdRef=\"{debug.Groups[5].Value}\"", File.ReadAllText(Path.Combine(project, debug.Groups[4].Value)));

        ReviewFixture.GitIn(repository, lines[^1].Split(' ')[1..]);
        Assert.Equal(["repository"], Directory.GetDirectories(fixture.Root).Select(Path.GetFileName));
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
        // Nothing here knows the options of Git, so the skills can have these commands only.
        if (command is "git status" or "git worktree add --detach ../orders-of-job <tag or commit>" or "git worktree remove ../orders-of-job") return null;
        if (!Regex.IsMatch(command, "^(?:super|uip) ")) return $"\"{command}\" is no command for a skill.";
        // Quotes and placeholders can hold blanks. Outside of them, another character can start a second command or a redirection.
        string plain = Regex.Replace(command, "'[^']*'|<(?:version|job key)>", "x");
        var other = Regex.Match(plain, @"[^\w ./-]");
        if (other.Success) return $"'{other.Value}' can have a meaning for the shell.";
        string[] words = plain.Split(' ', StringSplitOptions.RemoveEmptyEntries);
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
        var command = Regex.Match(Inline.Replace(prose, match => IsCommand(match.Groups[1].Value) ? "" : match.Value), @"\b(?:super|uip|git)(?!\s+command\b)\s.*");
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
