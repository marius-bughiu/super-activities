using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Super.Cli.Tests.Review;
using Super.Json.Activities;
using Xunit;

namespace Super.Cli.Tests.Provenance;

/// <summary>
/// Copies samples/agent-guardrails into a real repository and runs the scripts of its hook and pipelines. Stand-ins replace
/// the installed tools: dotnet tool run super starts the CLI of this build, and uip prints a prepared report.
/// </summary>
public sealed partial class GuardrailKitTests : IDisposable
{
    private static readonly string Data = AppContext.BaseDirectory, Kit = Path.Combine(Data, "agent-guardrails"), Originals = Path.Combine(Data, "guardrails");
    private readonly ReviewFixture _repository = new(), _tools = new();
    private readonly Dictionary<string, string> _environment = [];

    public GuardrailKitTests()
    {
        foreach (string file in Directory.EnumerateFiles(Kit, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
        {
            string target = Path.Combine(_repository.Root, Path.GetRelativePath(Kit, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        Tool("dotnet", """
            [ "$1" = tool ] || exit 9
            [ "$*" = 'tool restore --configfile checks/nuget.config' ] && exit 0
            [ "$2 $3" = 'run super' ] || exit 9
            shift 3
            exec "$REAL_DOTNET" "$SUPER_DLL" "$@"
            """);
        Tool("uip", """
            printf '%s\n' "$*" > "$UIP_REPORT.args"
            while [ $# -gt 0 ]; do
              if [ "$1" = --policy-file ] && [ -n "${UIP_RULES:-}" ]; then cat "$2" > "$UIP_RULES"; fi
              shift
            done
            cat "$UIP_REPORT"
            exit "$UIP_EXIT"
            """);
        _environment["REAL_DOTNET"] = Environment.ProcessPath is { } host && Path.GetFileNameWithoutExtension(host) == "dotnet" ? host
            : Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? ProgramPath.Find("dotnet")!;
        _environment["SUPER_DLL"] = Path.Combine(Data, "Super.Cli.dll");
        Analyzer(0);
        _repository.Git("init", "--quiet", "--initial-branch", "main");
        _repository.Git("config", "core.hooksPath", ".githooks");
    }

    public void Dispose()
    {
        _repository.Dispose();
        _tools.Dispose();
    }

    private void Tool(string name, string script)
    {
        string file = _tools.Write(Path.Combine("bin", name), "#!/bin/sh\n" + script.ReplaceLineEndings("\n") + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>Prepares the next answer of uip in the format of version 1.208.0. See docs/sarif.md.</summary>
    private void Analyzer(int exit, params string[] levels)
    {
        var summary = new JsonObject();
        foreach (string level in new[] { "Critical", "Error", "Warning", "Information", "Verbose" }) summary[level] = levels.Count(item => item == level);
        _environment["UIP_REPORT"] = _tools.Write("analyzer.json", new JsonObject
        {
            ["Result"] = exit == 0 ? "Success" : "Failure",
            ["Code"] = exit == 0 ? "Analyze" : "AnalyzeRuleViolation",
            ["ErrorCode"] = exit == 0 ? null : "execution_failed",
            ["Data"] = new JsonObject
            {
                ["Success"] = exit == 0,
                ["Findings"] = new JsonArray([.. levels.Select(level => new JsonObject
                {
                    ["ErrorCode"] = $"TEST-{level.ToUpperInvariant()}", ["RuleName"] = "Synthetic rule", ["Level"] = level, ["Description"] = "Private text", ["Recommendation"] = "",
                    ["DocumentationLink"] = "", ["FilePath"] = "Main.xaml", ["ActivityIdRef"] = "", ["ActivityDisplayName"] = ""
                })]),
                ["Summary"] = summary
            }
        }.ToJsonString());
        _environment["UIP_EXIT"] = exit.ToString();
    }

    /// <summary>Runs Git with the stand-ins in front. An alias starts the shell of Git, also on Windows.</summary>
    private async Task<(int Exit, string Text)> GitAsync(params string[] args)
    {
        var start = new ProcessStartInfo(ProgramPath.Find("git")!, ["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", .. args])
        {
            WorkingDirectory = _repository.Root, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var (name, value) in _environment) start.Environment[name] = value;
        start.Environment["PATH"] = Path.Combine(_tools.Root, "bin") + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        start.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_tools.Root, "no-global-config");
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        using var git = Process.Start(start)!;
        var errors = git.StandardError.ReadToEndAsync();
        string output = await git.StandardOutput.ReadToEndAsync();
        await git.WaitForExitAsync();
        return (git.ExitCode, output + await errors);
    }

    private async Task<string> StepAsync(int exit, string file, string command)
    {
        string reports = Path.Combine(_repository.Root, "reports");
        if (Directory.Exists(reports)) Directory.Delete(reports, recursive: true);
        string script = Assert.Single(Scripts(File.ReadAllText(Path.Combine(_repository.Root, file))), text => text.Contains(command));
        string path = _tools.Write("step.sh", script);
        // Both services start bash with -e. The shell of Git for Windows is bash itself, and another one there can be WSL.
        var (code, text) = await GitAsync("-c", "alias.step=!\"${BASH:-bash}\" -e \"$STEP\"", "step");
        Assert.True(code == exit, $"{file}: exit code {code}\n{script}\n{text}");
        return text;
    }

    /// <summary>The scripts in "run: |" and "- bash: |" of a pipeline.</summary>
    private static IEnumerable<string> Scripts(string yaml)
    {
        string[] lines = yaml.ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (!ScriptStart().IsMatch(lines[i])) continue;
            int indent = lines[i + 1].Length - lines[i + 1].TrimStart().Length;
            yield return string.Concat(lines.Skip(i + 1).TakeWhile(line => line.Length > indent && line[..indent].Trim().Length == 0).Select(line => line[indent..] + "\n"));
        }
    }

    [GeneratedRegex(@"(run|- bash): \|$")]
    private static partial Regex ScriptStart();

    private async Task CommitAsync(string message)
    {
        _repository.Git("add", "--all");
        var (exit, text) = await GitAsync("commit", "--quiet", "--message", message);
        Assert.True(exit == 0, text);
    }

    /// <summary>What GitHub and Azure Pipelines do for a pull request: they check out a merge into the target branch.</summary>
    private async Task<string> PullRequestAsync(int exit)
    {
        _environment["STEP"] = Path.Combine(_tools.Root, "step.sh").Replace('\\', '/');
        _repository.Git("switch", "--quiet", "--detach", "main");
        _repository.Git("merge", "--quiet", "--no-ff", "--no-verify", "--message", "Merge", "feature");
        _repository.Git("update-ref", "refs/remotes/origin/main", "main");
        _environment["SYSTEM_PULLREQUEST_TARGETBRANCH"] = "refs/heads/main";
        _environment["SYSTEM_PULLREQUEST_SOURCECOMMITID"] = _repository.Git("rev-parse", "feature");
        string github = await StepAsync(exit, ".github/workflows/automation-checks.yml", "provenance check");
        string azure = await StepAsync(exit, "azure-pipelines.yml", "provenance check");
        Assert.Equal(github, azure);
        _repository.Git("switch", "--quiet", "feature");
        return github;
    }

    [Fact]
    public async Task AnAgentsCommitNeedsAReviewOfItsLastVersion()
    {
        await CommitAsync("Add the project");
        // The entry in the sample is a review of exactly the committed file.
        string report = await ReviewFixture.ProvenanceAsync(0, "HEAD", "--repository", _repository.Root, "--format", "json");
        string records = File.ReadAllText(Path.Combine(_repository.Root, ".super/provenance.json"));
        AssertSchema(records);
        var entry = Assert.Single(JsonNode.Parse(records)!["files"]!.AsArray())!;
        var file = Assert.Single(JsonDocument.Parse(report).RootElement.GetProperty("files").EnumerateArray());
        Assert.Equal(((string)entry["path"]!, (string)entry["sha256"]!, "reviewed"),
            (file.GetProperty("path").GetString()!, file.GetProperty("sha256").GetString()!, file.GetProperty("review").GetString()));

        _repository.Git("switch", "--quiet", "--create", "feature");
        Edit("Orders/Main.xaml", "The import starts.", "The import starts now.");
        await CommitAsync("Change the message\n\nAssisted-by: codex:gpt-5");
        Assert.Contains("Orders/Main.xaml: The review is for another version.", await PullRequestAsync(1));
        Edit("Orders/project.json", "\"projectVersion\": \"1.0.0\"", "\"projectVersion\": \"1.0.1\"");
        await CommitAsync("Raise the version\n\nCo-Authored-By: Claude Opus 5.6 <noreply@anthropic.com>");
        string failure = await PullRequestAsync(1);
        Assert.Contains("Orders/project.json: No review is recorded.", failure);

        // A person pastes the printed entries and fills in an ID.
        var files = JsonNode.Parse(records)!;
        foreach (string line in failure.Split('\n').Where(line => line.StartsWith("  { \"path\"")))
            files["files"]!.AsArray().Add(JsonNode.Parse(line.Replace("\"reviewer\": \"\"", "\"reviewer\": \"employee-1042\"")));
        Assert.Equal(3, files["files"]!.AsArray().Count);
        AssertSchema(files.ToJsonString());
        _repository.Write(".super/provenance.json", files.ToJsonString());
        await CommitAsync("Review the changes");
        Assert.Contains("2 of 2 files from a coding agent have a review.", await PullRequestAsync(0));

        Edit("Orders/Main.xaml", "starts now", "starts soon");
        await CommitAsync("Change the message again");
        Assert.Contains("Orders/Main.xaml: The review is for another version.", await PullRequestAsync(1));
    }

    [Fact]
    public async Task TheHookChecksWhatIsStaged()
    {
        Edit("Orders/Main.xaml", "<super:SuperInitialize DisplayName=\"Attach monitoring\" />", "");
        _repository.Git("add", "--all");
        File.Copy(Path.Combine(Kit, "Orders/Main.xaml"), Path.Combine(_repository.Root, "Orders/Main.xaml"), overwrite: true);
        var (exit, text) = await GitAsync("commit", "--quiet", "--message", "Without Super Initialize");
        Assert.Equal(1, exit);
        Assert.Contains("The commit was stopped.", text);

        _repository.Git("add", "--all");
        Analyzer(1, "Error", "Warning");
        (exit, text) = await GitAsync("commit", "--quiet", "--message", "With a finding");
        Assert.Equal(1, exit);
        Assert.Contains("1   TEST-ERROR", text);
        Assert.DoesNotContain("TEST-WARNING", text);
        Assert.DoesNotContain("Private text", text);

        Analyzer(0, "Warning");
        (exit, text) = await GitAsync("commit", "--message", "With a warning");
        Assert.True(exit == 0, text);
        Assert.Contains("Import orders", text); // The outline.
        string args = File.ReadAllText(_environment["UIP_REPORT"] + ".args");
        Assert.Matches(@"^rpa analyze \S.*[/\\]repository[/\\]Orders --policy-file-type Studio --policy-file \S.*/checks/RuleConfig\.json --stop-on-rule-violation --log-level info --output json$", args.Trim());

        // The staged script and rules count too, and not the ones in the folder.
        string script = File.ReadAllText(Path.Combine(_repository.Root, "checks/check.sh"));
        Edit("checks/RuleConfig.json", "\"ErrorLevel\": \"Error\"", "\"ErrorLevel\": \"Warning\"");
        _repository.Write("checks/check.sh", "exit 0\n");
        _repository.Git("add", "Orders");
        _repository.Write("Orders/Next.xaml", File.ReadAllText(Path.Combine(_repository.Root, "Orders/Main.xaml")));
        _repository.Git("add", "Orders");
        _environment["UIP_RULES"] = _tools.Write("rules.json", "");
        Analyzer(1, "Error");
        (exit, text) = await GitAsync("commit", "--quiet", "--message", "With weak rules in the folder");
        Assert.Equal(1, exit);
        Assert.Contains("1   TEST-ERROR", text);
        Assert.Equal(File.ReadAllText(Path.Combine(Kit, "checks/RuleConfig.json")), File.ReadAllText(_environment["UIP_RULES"]));
        _repository.Write("checks/check.sh", "echo 'The staged script.'\nexit 1\n");
        _repository.Git("add", "checks");
        _repository.Write("checks/check.sh", script);
        (exit, text) = await GitAsync("commit", "--quiet", "--message", "With another script");
        Assert.Equal(1, exit);
        Assert.Contains("The staged script.", text);
        _repository.Git("add", "checks");
        Analyzer(0);
        await CommitAsync("Change the rules");
        Assert.Contains("\"ErrorLevel\": \"Warning\"", File.ReadAllText(_environment["UIP_RULES"]));

        // A commit without a project file does not wait for the analyzer.
        Analyzer(1, "Error");
        _repository.Write("notes.txt", "x\n");
        await CommitAsync("Add notes");
    }

    [Theory]
    [InlineData(".github/workflows/automation-checks.yml")]
    [InlineData("azure-pipelines.yml")]
    public async Task ThePipelinesFailOnErrors(string file)
    {
        _environment["STEP"] = Path.Combine(_tools.Root, "step.sh").Replace('\\', '/');
        await CommitAsync("Add the project");
        Analyzer(0, "Warning", "Information");
        await StepAsync(0, file, "check.sh");
        Assert.Contains("Import orders", File.ReadAllText(Path.Combine(_repository.Root, "reports/digest.txt")));

        Analyzer(1, "Error");
        Assert.Contains("1   TEST-ERROR", await StepAsync(1, file, "check.sh"));
        Analyzer(1, "Critical");
        Assert.Contains("1   TEST-CRITICAL", await StepAsync(1, file, "check.sh"));
        // As if --stop-on-rule-violation had no effect.
        Analyzer(0, "Error");
        Assert.Contains("1   TEST-ERROR", await StepAsync(1, file, "check.sh"));
        // As if another problem stopped the CLI after a clean report.
        Analyzer(0);
        _environment["UIP_EXIT"] = "3";
        await StepAsync(1, file, "check.sh");
        _environment["UIP_REPORT"] = _tools.Write("broken.json", "The compiler crashed.");
        Assert.Contains("did not finish. It ended with exit code 3.", await StepAsync(1, file, "check.sh"));

        Analyzer(0);
        Edit("Orders/Main.xaml", "<super:SuperInitialize DisplayName=\"Attach monitoring\" />", "");
        await StepAsync(1, file, "check.sh");
    }

    [Fact]
    public void TheKitPinsTheSameVersionsAsThisRepository()
    {
        string ours = File.ReadAllText(Path.Combine(Originals, "ci.yml")) + File.ReadAllText(Path.Combine(Originals, "robot-compatibility.yml"));
        string[] uses = [.. File.ReadAllLines(Path.Combine(Kit, ".github/workflows/automation-checks.yml")).Where(line => line.Contains("uses:")).Select(line => line[(line.IndexOf("uses:") + 5)..].Trim())];
        Assert.Equal(6, uses.Length);
        Assert.All(uses, action => Assert.Matches("^[a-z/-]+@[0-9a-f]{40} # v", action));
        Assert.All(uses, action => Assert.Contains(action, ours));
        foreach (string name in new[] { "package.json", "package-lock.json" })
            Assert.Equal(File.ReadAllText(Path.Combine(Originals, name)).Replace("super-robot-checks", "automation-checks").ReplaceLineEndings("\n"),
                File.ReadAllText(Path.Combine(Kit, name)).ReplaceLineEndings("\n"));

        // The same rules, but a secret stops the pipeline.
        var rules = JsonNode.Parse(File.ReadAllText(Path.Combine(Originals, "RuleConfig.json")))!;
        foreach (var rule in rules["Rules"]!.AsArray())
            if (((string)rule!["Id"]!).StartsWith("SUPER-SEC-") && (string)rule["ErrorLevel"]! == "Warning") rule["ErrorLevel"] = "Error";
        Assert.True(JsonNode.DeepEquals(rules, JsonNode.Parse(File.ReadAllText(Path.Combine(Kit, "checks/RuleConfig.json")))));
    }

    [Fact]
    public void NoNewFileCanReplaceTheTools()
    {
        // The last match counts. So everything has an owner except the files that these patterns free.
        string[] rules = [.. File.ReadAllLines(Path.Combine(Kit, ".github/CODEOWNERS")).Where(line => line.Length != 0 && line[0] != '#')];
        Assert.Equal(["* @your-organization/automation-reviewers", "/Orders/**/*.xaml", "/Orders/**/*.cs"], rules);

        // NuGet would else read every nuget.config from the current folder up. No project is below checks, so this file changes nothing else.
        var sources = XDocument.Load(Path.Combine(Kit, "checks/nuget.config")).Root!.Element("packageSources")!.Elements().ToList();
        Assert.Equal(["clear", "add"], sources.Select(source => source.Name.LocalName));
        Assert.Equal("https://api.nuget.org/v3/index.json", (string?)sources[1].Attribute("value"));
        foreach (string file in new[] { ".github/workflows/automation-checks.yml", "azure-pipelines.yml", "README.md" })
        {
            var restores = File.ReadAllLines(Path.Combine(Kit, file)).Where(line => line.Contains("dotnet tool restore")).ToList();
            Assert.Equal(2, restores.Count);
            Assert.All(restores, line => Assert.Contains("dotnet tool restore --configfile checks/nuget.config", line));
        }
    }

    private static void AssertSchema(string json) =>
        Assert.Empty(JsonSchemaValidator.Validate(json, File.ReadAllText(Path.Combine(Data, "provenance.schema.json"))));

    private void Edit(string path, string old, string text)
    {
        string content = File.ReadAllText(Path.Combine(_repository.Root, path));
        Assert.Contains(old, content);
        _repository.Write(path, content.Replace(old, text));
    }
}
