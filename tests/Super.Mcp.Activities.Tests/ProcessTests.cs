using System.Activities;
using System.Activities.Statements;
using System.Diagnostics;
using System.Text.Json;
using Super.Extensions;
using Super.Shared;
using Xunit;
using static Super.Mcp.Activities.Tests.Make;

namespace Super.Mcp.Activities.Tests;

/// <summary>A local server starts clean and never outlives its scope.</summary>
public sealed class ProcessTests
{
    private const string Ai = TelemetrySchema.Prefix + "ai.";

    /// <summary>The server, and a program that it started and forgot.</summary>
    private static async Task<int[]> Started(Server server)
    {
        var (file, ids) = (server.File("ids"), "");
        await Until(() =>
        {
            try { ids = File.ReadAllText(file); }
            catch (IOException) { /* The server has not written the file yet, or Windows sees it still open. */ }
            return ids.Contains(' ');
        });
        return ids.Split(' ').Select(int.Parse).ToArray();
    }

    // .NET follows the parent of each process on macOS and misses a child whose parent ended first. Robots run on
    // Windows and Linux, where a job object and a process group hold it.
    private static async Task HaveEnded(int[] ids, bool parentFirst)
    {
        if (parentFirst && OperatingSystem.IsMacOS())
        {
            using var left = Process.GetProcessById(ids[1]);
            left.Kill();
        }
        await Until(() => !ids.Any(Server.Runs));
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var limit = Stopwatch.StartNew(); !condition(); await Task.Delay(20))
            if (limit.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException();
    }

    [Fact]
    public async Task TheServerEndsWithTheScope()
    {
        using var server = Server.Stdio(null, "--child", "@ids");
        bool? runs = null;
        var job = new Job(new Sequence
        {
            Activities = { server.Scope(new ListMcpTools()), Step(() => runs = Server.Runs(Started(server).Result[0])) }
        }, server.Allow());
        await job.Succeeds();
        // The next activity can already rely on it.
        Assert.False(runs);
        var ids = await Started(server);
        await HaveEnded(ids, parentFirst: true);
    }

    [Fact]
    public async Task TheServerEndsWhenTheBodyFails()
    {
        using var server = Server.Stdio(null, "--child", "@ids");
        var job = new Job(server.Scope(Step(() => throw new InvalidOperationException("Mine"))), server.Allow());
        Assert.Equal("Mine", (await job.Fails<InvalidOperationException>()).Message);
        var ids = await Started(server);
        await HaveEnded(ids, parentFirst: true);
    }

    [Fact]
    public async Task TheServerEndsWhenTheJobIsCanceledDuringACall()
    {
        using var server = Server.Stdio(null, "--child", "@ids");
        var job = new Job(server.Scope(new CallMcpTool { Tool = "wait", ArgumentsJson = """{"milliseconds":60000}""" }), server.Allow("wait"));
        job.App.Run();
        var ids = await Started(server);
        await Until(() => server.Methods.Contains("tools/call"));
        job.App.Cancel(TimeSpan.FromSeconds(20));
        Assert.Null(await job.End());
        await HaveEnded(ids, parentFirst: true);
        Assert.Equal("canceled", Job.Field(Assert.Single(job.Records), Ai + "outcome"));
        Assert.Contains("notifications/cancelled", server.Methods);
    }

    [Fact]
    public async Task TheServerEndsAtOnceWhenTheJobIsAborted()
    {
        using var server = Server.Stdio(null, "--child", "@ids");
        var job = new Job(server.Scope(new CallMcpTool { Tool = "wait", ArgumentsJson = """{"milliseconds":60000}""" }), server.Allow("wait"));
        job.App.Run();
        var ids = await Started(server);
        await Until(() => server.Methods.Contains("tools/call"));
        job.App.Abort("Stop");
        await job.End();
        await HaveEnded(ids, parentFirst: false);
    }

    [Fact]
    public async Task ACancellationWhileTheServerStartsEndsIt()
    {
        var scope = new McpClientScope { Command = "dotnet", Arguments = In(new[] { Server.Program, "wait" }), Body = new() { Handler = Step(() => { }) } };
        var job = new Job(scope, """{"servers":[{"command":"dotnet","arguments":["*"]}]}""");
        job.App.Run();
        await Task.Delay(500);
        var time = Stopwatch.StartNew();
        job.App.Cancel(TimeSpan.FromSeconds(20));
        Assert.Null(await job.End());
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task AServerThatEndsItselfFailsTheCall()
    {
        using var server = Server.Stdio();
        var job = new Job(server.Scope(new CallMcpTool { Tool = "stop" }), server.Allow("stop"));
        Assert.Contains("exit code 7", (await job.Fails<McpConnectionException>()).Message);
        Assert.Equal("failed", Job.Field(Assert.Single(job.Records), Ai + "outcome"));
    }

    [Fact]
    public async Task AServerThatDoesNotStartExplainsItselfInTheLogWithoutSecrets()
    {
        using var server = Server.With(["API_KEY"], "--refuse", "Bad key synthetic-key-4711 for dana@example.com");
        var scope = server.Scope(new ListMcpTools());
        scope.SecretVariables = In(new Dictionary<string, System.Security.SecureString> { ["API_KEY"] = Job.Secret("synthetic-key-4711") });
        var job = new Job(scope, server.Allow());
        var error = await job.Fails<McpConnectionException>();
        Assert.Contains("exit code 3", error.Message);
        Assert.DoesNotContain("Bad key", error.Message);
        var line = Assert.Single(job.Log, text => text.Contains("SUPER-D027"));
        Assert.Contains("Bad key", line);
        Assert.All(job.Log, text => Assert.DoesNotContain("synthetic-key-4711", text));
        Assert.All(job.Log, text => Assert.DoesNotContain("dana@example.com", text));
    }

    // The text is longer than the buffer, so its start is cut off in the middle of the secret.
    [Theory, InlineData(""), InlineData("\n")]
    public async Task ALongErrorOutputShowsNoPartOfASecret(string end)
    {
        const string secret = "synthetic-abcdefghijklmnopqrstuvwxyz0123456789-abcdefghijklmnopq";
        string rest = "Bad key " + new string('.', 8 * 1024 - secret.Length / 2 - 40) + " no such account" + end;
        using var server = Server.With(["API_KEY"], "--refuse", secret + rest);
        var scope = server.Scope(new ListMcpTools());
        scope.SecretVariables = In(new Dictionary<string, System.Security.SecureString> { ["API_KEY"] = Job.Secret(secret) });
        var job = new Job(scope, server.Allow());
        await job.Fails<McpConnectionException>();
        Assert.Contains("no such account", Assert.Single(job.Log, text => text.Contains("SUPER-D027")));
        Assert.All(job.Log, text => Assert.DoesNotContain("0123456789", text));
        Assert.All(job.Log, text => Assert.DoesNotContain("klmnopq", text));
    }

    // Between half and three quarters of the time for a server with both protocols. One with only the new protocol may need longer.
    [Theory, InlineData(null, 10_500, 20), InlineData(Server.Modern, 6500, 12)]
    public async Task AServerThatNeedsMoreThanHalfOfTheTimeKeepsTheNewestRevision(string? version, int delay, int limit)
    {
        using var server = Server.Stdio(version, "--delay", $"{delay}");
        var scope = server.Scope(new CallMcpTool { Tool = "echo", ArgumentsJson = """{"message":"a"}""" });
        scope.ConnectTimeout = TimeSpan.FromSeconds(limit);
        var job = new Job(scope, server.Allow("echo"));
        await job.Succeeds();
        // A handshake would tie a server with both protocols to the old one.
        if (version == null) Assert.DoesNotContain("initialize", server.Methods);
        Assert.Contains(job.Log, line => line.EndsWith($"with the protocol revision {Server.Modern}."));
    }

    [Fact]
    public async Task ASilentProgramTimesOut()
    {
        var scope = new McpClientScope
        {
            Command = "dotnet", Arguments = In(new[] { Server.Program, "wait" }), ConnectTimeout = TimeSpan.FromSeconds(1), Body = new() { Handler = Step(() => { }) }
        };
        Assert.Contains("within 1 s", (await new Job(scope, """{"servers":[{"command":"dotnet","arguments":["*"]}]}""").Fails<McpTimeoutException>()).Message);
    }

    [Fact]
    public async Task TheServerGetsOnlyNamedVariables()
    {
        using var server = Server.With(["MODE", "API_KEY"]);
        var (names, open, secret) = (new Slot<string>(), new Slot<string>(), new Slot<string>());
        var scope = server.Scope(new CallMcpTool { Tool = "environment", Text = names.Out },
            new CallMcpTool { Tool = "variable", ArgumentsJson = """{"name":"MODE"}""", Text = open.Out },
            new CallMcpTool { Tool = "variable", ArgumentsJson = """{"name":"API_KEY"}""", Text = secret.Out });
        scope.EnvironmentVariables = In(new Dictionary<string, string> { ["MODE"] = "test" });
        scope.SecretVariables = In(new Dictionary<string, System.Security.SecureString> { ["API_KEY"] = Job.Secret("synthetic") });
        Environment.SetEnvironmentVariable("SUPER_TEST_CREDENTIAL", "leak");
        try { await new Job(scope, server.Allow("environment", "variable")).Succeeds(); }
        finally { Environment.SetEnvironmentVariable("SUPER_TEST_CREDENTIAL", null); }
        Assert.DoesNotContain("SUPER_TEST_CREDENTIAL", names.Value);
        Assert.Contains("PATH", names.Value, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(("test", "synthetic"), (open.Value, secret.Value));
    }

    [Theory, InlineData("./server"), InlineData("tools/server"), InlineData("super-mcp-missing")]
    public async Task AProgramIsNeverFoundInTheCurrentDirectory(string command)
    {
        using var server = Server.Stdio();
        var file = Path.Combine(Environment.CurrentDirectory, "super-mcp-missing");
        await File.WriteAllTextAsync(file, "#!/bin/sh\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var scope = new McpClientScope { Command = command, Body = new() { Handler = Step(() => { }) } };
            Assert.Contains("Cannot find the program", (await new Job(scope, $"{{\"servers\":[{{\"command\":\"{command}\"}}]}}").Fails<McpConnectionException>()).Message);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task AMessageAboveTheLimitEndsTheConnection()
    {
        using var server = Server.Stdio();
        var job = new Job(server.Scope(new CallMcpTool { Tool = "large", ArgumentsJson = $"{{\"length\":{McpLimits.MessageBytes}}}" }), server.Allow("large"));
        Assert.Contains("above 16 MiB", (await job.Fails<McpConnectionException>()).Message);
    }

    [Fact]
    public async Task ARelativeWorkingFolderIsAMistake()
    {
        using var server = Server.Stdio();
        var scope = server.Scope(new ListMcpTools());
        scope.WorkingFolder = "data";
        Assert.Contains("full path", (await new Job(scope, server.Allow()).Fails<McpException>()).Message);
        scope.WorkingFolder = Path.Combine(Path.GetTempPath(), "super-mcp-missing");
        Assert.Contains("does not exist", (await new Job(scope, server.Allow()).Fails<McpConnectionException>()).Message);
    }

    [Fact]
    public async Task APathForTheServerDoesNotReplaceTheProgram()
    {
        using var server = Server.With(["PATH"]);
        string name = OperatingSystem.IsWindows() ? "dotnet.cmd" : "dotnet", fake = server.File(name);
        await File.WriteAllTextAsync(fake, OperatingSystem.IsWindows() ? "@exit /b 9\r\n" : "#!/bin/sh\nexit 9\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var path = new Slot<string>();
        var scope = server.Scope(new CallMcpTool { Tool = "variable", ArgumentsJson = """{"name":"PATH"}""", Text = path.Out });
        var folder = Path.GetDirectoryName(fake)!;
        scope.EnvironmentVariables = In(new Dictionary<string, string> { ["PATH"] = folder });
        await new Job(scope, server.Allow("variable")).Succeeds();
        // The server itself still gets it.
        Assert.StartsWith(folder, path.Value);
    }

    /// <summary>Creates a script like npx, which passes everything on to dotnet. On Windows it is a batch file.</summary>
    private static string Script(Server server, params string[] first)
    {
        var folder = Directory.CreateDirectory(server.File("R&D (new) tools"));
        bool windows = OperatingSystem.IsWindows();
        var file = Path.Combine(folder.FullName, windows ? "start server.cmd" : "start server");
        string line = string.Join(' ', first.Select(argument => $"\"{argument}\"").Prepend("dotnet"));
        File.WriteAllText(file, windows ? $"@echo off\r\n{line} %*\r\n" : $"#!/bin/sh\nexec {line} \"$@\"\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return file;
    }

    // Windows starts cmd.exe for a batch file, which reads the command line in its own way.
    [Fact]
    public async Task AScriptPassesOnArgumentsAndStreams()
    {
        string[] arguments =
        [
            "-y", "@scope/server@1.2.3", "C:\\Program Files\\data", "C:\\Program Files\\data\\", "C:\\data\\", "", "--option=value", "--option=two  words",
            "a,b;c", "(a)", "a) b", "it's", "*", "?", "~", "$HOME", "`a`", "[1]{2}", "#", "+", "/c", "/?", "-", "a\tb", "Grüße 日本"
        ];
        using var server = Server.Stdio();
        var process = ChildProcess.Start(Script(server, Server.Program, "arguments"), arguments, ChildEnvironment.Create([]));
        try
        {
            await process.Input.WriteAsync("first & second\n"u8.ToArray());
            process.Input.Close();
            using var output = new StreamReader(process.Output);
            var received = JsonSerializer.Deserialize<JsonElement>(await output.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(60)));
            Assert.Equal(arguments, received.GetProperty("arguments").EnumerateArray().Select(item => item.GetString()!));
            Assert.Equal("first & second\n", received.GetProperty("input").GetString());
            // On Windows this is the exit code of the last command in the batch file.
            Assert.Equal(5, await process.Exited.WaitAsync(TimeSpan.FromSeconds(60)));
        }
        finally { await process.CloseAsync(TimeSpan.FromSeconds(5)); }
        Assert.Contains("on the error stream", process.Errors.Text);
    }

    [Fact]
    public async Task AServerBehindAScriptWorksAndEndsWithTheScope()
    {
        using var server = Server.Stdio(null, "--child", "@ids");
        var text = new Slot<string>();
        var scope = server.Scope(new CallMcpTool { Tool = "echo", ArgumentsJson = """{"message":"a & b"}""", Text = text.Out });
        string script = Script(server);
        scope.Command = script;
        var allowed = JsonSerializer.Serialize(new { servers = new[] { new { command = script, arguments = server.Arguments, tools = new[] { "echo" } } } });
        await new Job(scope, allowed).Succeeds();
        Assert.Equal("Echo: a & b", text.Value);
        await HaveEnded(await Started(server), parentFirst: true);
    }

    [Theory]
    // A line break is a safe place to start.
    [InlineData("tail of a secret-1\nnext", true, "next")]
    [InlineData("complete secret-1", false, "complete ***")]
    // The secret has lines of its own, and the cut was in the first one.
    [InlineData("first\nsecond-line\nthird-line\nrest", true, "\nrest", "the-first\nsecond-line\nthird-line")]
    [InlineData("secret-1 and secret-1-long", false, "*** and ***", "secret-1", "secret-1-long")]
    [InlineData("a b c", false, "a b c", "b")]
    // Nothing of a secret stays when another one starts inside it. The same value can be in two variables.
    [InlineData("the abcdefgh end", false, "the *** end", "abcd", "cdefgh", "abcd")]
    public void AnErrorOutputLosesItsSecrets(string text, bool cut, string expected, params string[] secrets)
    {
        if (secrets.Length == 0) secrets = ["secret-1"];
        // What ChildProcess does with a text that lost its start.
        if (cut) text = text[(text.IndexOf('\n') + 1)..];
        Assert.Equal(expected, new ProgramErrors(text, cut).Without(secrets, "***"));
    }
}
