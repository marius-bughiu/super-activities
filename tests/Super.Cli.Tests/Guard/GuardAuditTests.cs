using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Super.Cli.Guard;
using Xunit;

namespace Super.Cli.Tests.Guard;

public sealed class GuardAuditTests : IDisposable
{
    // Synthetic values in the format of a GitHub token and a JSON web token.
    private const string Token = "ghp_x7Kq2mVb9TzR4wLn8YcJ5sHd3fGa6pEu1oXi";
    private const string SmallToken = "glpat-nvrpkmwdhqsjtxbzlcfa";
    private const string AccessKey = "AKIA" + "QYLPMN5HHHFPZAM2";
    private const string Jwt = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiI0NzExIn0.c2lnbmF0dXJlLXZhbHVlLTEyMw";

    private readonly GuardFolder _guard = new();
    public void Dispose() => _guard.Dispose();

    [Fact]
    public void EachDecisionAboutUipWritesOneRecordOfThePublishedSchema()
    {
        foreach (string command in new[] { "uip rpa analyze", "uip rpa publish", "uip rpa obliterate", "cd a && uip rpa analyze", "ssh host uip" })
            _guard.Decide(command);
        _guard.Decide("git status");
        _guard.Decide("echo uip");
        var records = _guard.Records();
        Assert.Equal([
            ("uip rpa analyze", "allow", "class: local", "local"),
            ("uip rpa publish", "ask", "class: publish", "publish"),
            ("uip rpa obliterate", "deny", "unknown", null),
            ("uip rpa analyze", "none", "class: local", "local"),
            ("(not readable)", "deny", "unreadable", null)
        ], records.Select(record => (record["agent.command"], record["agent.decision"], record["agent.rule"], record.GetValueOrDefault("agent.command_class"))));
        Assert.All(records, record =>
        {
            Assert.Equal(("agent.command", "Reported", "claude-code", "session-1", "call-1"), (record["security.event"],
                record["security.outcome"], record["agent.name"], record["agent.session.id"], record["agent.tool_call.id"]));
            Assert.Equal(Path.GetTempPath(), record["agent.cwd"]);
        });
        Assert.Equal(records.Count, records.Select(record => record["security.id"]).Distinct().Count());
    }

    [Theory]
    [InlineData("uip or assets create ApiKey " + Token)]
    [InlineData("uip or assets create ApiKey plain-value-4821")]
    [InlineData("uip or assets update 5b1c5d3e-94a1-4d0c-9d0f-3c1c2f0a7a11 4821482148")]
    [InlineData("uip login --client-secret " + Token)]
    [InlineData("uip login --client-secret plain-value-4821")]
    [InlineData("uip login --client-secret=plain-value-4821")]
    [InlineData("uip login --client-secret -plain-value-4821")]
    [InlineData("uip login --client-secret --plain-value-x4821")]
    [InlineData("uip login --client-secret --tenant=plain-value-4821")]
    [InlineData("uip login --client-secret --tenant plain-value-4821")]
    [InlineData("uip login --client-secret --yes=plain-value-4821")]
    [InlineData("uip login --brand-new-secret plain-value-4821")]
    [InlineData("uip login -pplain-value-4821")]
    [InlineData("uip login 'plain-value-4821 with words'")]
    [InlineData("uip or jobs list --folder-path " + Token)]
    [InlineData("uip or jobs list --folder-path=" + Jwt)]
    [InlineData("uip rpa analyze " + Jwt)]
    [InlineData("uip rpa plain-value-4821")]
    [InlineData("uip " + Token + " analyze")]
    [InlineData("uip api GET /x --header 'Authorization: Bearer " + Jwt + "'")]
    [InlineData("TOKEN=" + Token + " uip rpa publish")]
    [InlineData("curl -H 'Authorization: Bearer " + Token + "' x | uip rpa publish")]
    [InlineData("ssh host uip login --client-secret plain-value-4821")]
    // A token without digits and capital letters looks like a command.
    [InlineData($"uip {SmallToken}")]
    [InlineData($"uip or {SmallToken} --{SmallToken}")]
    // The answer names a program that the guard does not know.
    [InlineData($"{SmallToken} uip")]
    [InlineData($"./{SmallToken}.sh uip")]
    [InlineData($"./{SmallToken}/run uip")]
    [InlineData($"echo uip | {SmallToken}")]
    [InlineData($"sudo {SmallToken} uip")]
    [InlineData($"{AccessKey} uip")]
    [InlineData($"{Token} uip")]
    public void SecretsStayOutOfTheRecordAndTheAnswer(string command)
    {
        string answer = _guard.Send(GuardFolder.Payload("claude-code", command));
        string text = answer + string.Concat(Directory.GetFiles(_guard.Audit).Select(File.ReadAllText));
        // A random ID or the time can hold these digits by chance.
        var record = Assert.Single(_guard.Records());
        foreach (string field in new[] { "security.id", "security.time" }) text = text.Replace(record[field], "");
        // A name in small letters would still give an access key away.
        foreach (string secret in new[] { Token, SmallToken, AccessKey, Jwt, "4821", "plain-value", "with words" }) Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData($$$"""{"version":1,"commands":{"{{{SmallToken}}}":"allow"}}""")]
    [InlineData($$$"""{"version":1,"classes":{"{{{Token}}}":"allow"}}""")]
    [InlineData($$"""{"version":1,"{{AccessKey}}":1}""")]
    [InlineData("""{"version":1,"commands":{"password=Kx7!rainy-Tulip-4821":"allow"}}""")]
    public void SecretsInAnInvalidPolicyStayOutOfTheAnswer(string policy)
    {
        string answer = _guard.Send(GuardFolder.Payload("claude-code", "uip rpa analyze"), policy: _guard.Policy(policy));
        Assert.Contains("an entry", answer);
        Assert.Contains("\"deny\"", answer);
        foreach (string secret in new[] { Token, SmallToken, AccessKey, "4821" }) Assert.DoesNotContain(secret, answer);
    }

    [Theory]
    [InlineData($"uip rpa publish --tenant{SmallToken} a", "Use --tenant. Other options can reach every tenant.")]
    [InlineData($"uip rpa publish --yes --folder-{SmallToken} a", "Use --folder-path. Other options can reach every folder.")]
    [InlineData($"uip rpa publish --organization{SmallToken} a", "--organization can select another tenant.")]
    [InlineData($"uip rpa publish --a{SmallToken}-organization a", "--organization can select another tenant.")]
    public void SecretsInTheNameOfAnOptionStayOutOfTheAnswer(string command, string expected)
    {
        string answer = _guard.Send(GuardFolder.Payload("claude-code", command), policy: _guard.Policy("""{"version":1,"tenants":["Dev"],"folders":["Shared"]}"""));
        Assert.Contains(expected, answer);
        Assert.DoesNotContain(SmallToken, answer);
    }

    [Theory]
    // A call that only prints something is recorded as it is.
    [InlineData("uip", "uip")]
    [InlineData("uip --version", "uip --version")]
    [InlineData("uip -v", "uip -v")]
    [InlineData("uip --help", "uip --help")]
    [InlineData("uip or jobs start -h", "uip or jobs start -h")]
    [InlineData("uip --output json --version", "uip --output json --version")]
    [InlineData("uip rpa analyze 22>/dev/null", "uip rpa analyze ***")]
    // A secret can end like a project file.
    [InlineData("uip rpa analyze -phunter.cs", "uip rpa analyze ***")]
    [InlineData("uip rpa analyze -Phunter.xaml Main.xaml", "uip rpa analyze *** ***")]
    [InlineData("uip rpa analyze Password=hunter.cs", "uip rpa analyze ***")]
    [InlineData("uip rpa analyze https://feed.example.org/hunter/a.nupkg", "uip rpa analyze ***")]
    [InlineData("uip rpa analyze ''", "uip rpa analyze ***")]
    [InlineData("uip rpa analyze ./src/Main.xaml", "uip rpa analyze ./src/Main.xaml")]
    // Options in front of the command and between its words stay in the record.
    [InlineData("uip --profile Prod or jobs start Key", "uip or jobs start --profile Prod ***")]
    [InlineData("uip or --output=json jobs --verbose list --limit 5", "uip or jobs list --output=json --verbose --limit 5")]
    [InlineData("uip --profile \"$TOKEN\" or jobs list", "uip --profile *** or *** ***")]
    [InlineData("uip --client-secret plain-value-4821 or jobs list", "uip --client-secret *** or *** ***")]
    [InlineData("uip unknown-word", "uip unknown-word")]
    public void ARecordShowsEveryPartOfTheCall(string command, string expected)
    {
        _guard.Decide(command);
        Assert.Equal(expected, Assert.Single(_guard.Records())["agent.command"]);
    }

    [Fact]
    public void ARecordShowsHarmlessArguments()
    {
        _guard.Decide("uip rpa publish Orders.1.0.0.nupkg --personal-workspace --tenant Dev --brand-new-option --tenant Dev --output json");
        Assert.Equal("uip rpa publish Orders.1.0.0.nupkg --personal-workspace --tenant Dev --brand-new-option *** *** --output json",
            Assert.Single(_guard.Records())["agent.command"]);
        Directory.Delete(_guard.Audit, recursive: true);

        _guard.Decide("uip or jobs start 5b1c5d3e-94a1-4d0c-9d0f-3c1c2f0a7a11 --folder-path 'Shared/Orders' --input-arguments '{}' --yes --tenant=Dev");
        Assert.Equal("uip or jobs start 5b1c5d3e-94a1-4d0c-9d0f-3c1c2f0a7a11 --folder-path Shared/Orders --input-arguments *** --yes --tenant=Dev",
            Assert.Single(_guard.Records())["agent.command"]);
    }

    [Fact]
    public void ALongCommandKeepsTheRecordValid()
    {
        _guard.Decide(string.Join(" && ", Enumerable.Repeat("uip or jobs list --folder-path Shared/Orders", 2000)));
        Assert.Equal(4096, Assert.Single(_guard.Records())["agent.command"].Length);
        // A value that is too long for a name stays out.
        Directory.Delete(_guard.Audit, recursive: true);
        _guard.Decide("uip or jobs list --folder-path " + new string('a', 200_000));
        Assert.Equal("uip or jobs list --folder-path ***", Assert.Single(_guard.Records())["agent.command"]);
    }

    [Fact]
    public void TheRecordNamesTheCheckedOutCommit()
    {
        const string first = "0123456789abcdef0123456789abcdef01234567", second = "89abcdef0123456789abcdef0123456789abcdef";
        string project = Path.Combine(_guard.Root, "repo", "src"), git = Path.Combine(_guard.Root, "repo", ".git");
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(Path.Combine(git, "refs", "heads", "team"));
        string? Read() => GitHead.Read(project);

        File.WriteAllText(Path.Combine(git, "HEAD"), first + "\n");
        Assert.Equal(first, Read());
        File.WriteAllText(Path.Combine(git, "HEAD"), "ref: refs/heads/team/main\n");
        Assert.Null(Read());
        File.WriteAllText(Path.Combine(git, "packed-refs"), $"# pack-refs\n{first} refs/heads/main\n{second} refs/heads/team/main\n");
        Assert.Equal(second, Read());
        File.WriteAllText(Path.Combine(git, "refs", "heads", "team", "main"), first + "\n");
        Assert.Equal(first, Read());

        // A linked worktree keeps HEAD in a folder of its own and shares the branches.
        string linked = Path.Combine(_guard.Root, "linked"), data = Path.Combine(git, "worktrees", "linked");
        Directory.CreateDirectory(linked);
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(linked, ".git"), $"gitdir: {data}\n");
        File.WriteAllText(Path.Combine(data, "HEAD"), "ref: refs/heads/team/main\n");
        File.WriteAllText(Path.Combine(data, "commondir"), "../..\n");
        Assert.Equal(first, GitHead.Read(linked));

        _guard.Send(GuardFolder.Payload("codex", "uip rpa analyze", folder: linked), "codex");
        Assert.Equal(first, Assert.Single(_guard.Records())["agent.git.commit"]);
        File.WriteAllText(Path.Combine(data, "HEAD"), "ref: ../../secret\n");
        Assert.Null(GitHead.Read(linked));
    }

    [Fact]
    public void WithoutARecordTheCommandIsDenied()
    {
        File.WriteAllText(_guard.Audit, "not a folder");
        string answer = _guard.Send(GuardFolder.Payload("claude-code", "uip rpa analyze"));
        Assert.Equal("deny", GuardFolder.Decision(answer));
        Assert.Contains("audit record", answer);
        Assert.Equal("none", _guard.Decide("git status"));
    }

    [Fact]
    public void TheFileIsPrivateAndNeverALink()
    {
        _guard.Decide("uip rpa analyze");
        string file = Assert.Single(Directory.GetFiles(_guard.Audit));
        Assert.Equal($"super-agent-{DateTime.UtcNow:yyyy-MM-dd}.jsonl", Path.GetFileName(file));
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_guard.Audit));

        string target = Path.Combine(_guard.Root, "other.txt");
        File.Move(file, target);
        File.CreateSymbolicLink(file, target);
        long length = new FileInfo(target).Length;
        Assert.Equal("deny", _guard.Decide("uip rpa analyze"));
        Assert.Equal(length, new FileInfo(target).Length);
    }

    [Fact]
    public void ALineThatACrashCutOffDoesNotDamageTheNextOne()
    {
        string path = AuditFile.Append(_guard.Audit, DateTime.UtcNow, "{}");
        File.AppendAllText(path, "{\"torn");
        AuditFile.Append(_guard.Audit, DateTime.UtcNow, "{\"next\":1}");
        Assert.Equal(["{}", "{\"torn", "{\"next\":1}"], File.ReadAllLines(path));
    }

    [Fact]
    public async Task SeveralProcessesCanWriteAtTheSameTime()
    {
        const int processes = 8;
        string payload = GuardFolder.Payload("claude-code", "uip rpa publish");
        await Task.WhenAll(Enumerable.Range(0, processes).Select(_ => GuardProcess.Run(payload, "--agent", "claude-code", "--audit", _guard.Audit)));
        Assert.Equal(processes, _guard.Records().Count);
    }
}

/// <summary>Starts the real command, as an agent does.</summary>
internal static class GuardProcess
{
    internal static Task<(int Exit, string Output, string Error)> Run(string payload, params string[] args) => Run(payload, true, "", args);

    /// <param name="payload">What the agent writes.</param>
    /// <param name="close">False if the agent keeps the input open until the guard ends.</param>
    /// <param name="threads">The number of threads in the pool, or empty for the normal one.</param>
    /// <param name="args">The options of the guard.</param>
    internal static async Task<(int Exit, string Output, string Error)> Run(string payload, bool close, string threads, params string[] args)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        foreach (string arg in (string[])[typeof(Program).Assembly.Location, "guard", .. args]) start.ArgumentList.Add(arg);
        // The largest number is never below the smallest one, which is the number of processors.
        foreach (string setting in threads.Length > 0 ? new[] { "Min", "Max" } : []) start.Environment[$"DOTNET_ThreadPool_Force{setting}WorkerThreads"] = threads;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var process = Process.Start(start)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            // An asynchronous write waits for a thread of the pool on Windows. While other tests use them all, the guard could give up first.
            process.StandardInput.Write(payload);
            if (close) process.StandardInput.Close();
            else process.StandardInput.Flush();
            await process.WaitForExitAsync(limit.Token);
            return (process.ExitCode, await output, await error);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }
}
