using System.Activities;
using System.Activities.Statements;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using static Super.CodingAgents.Activities.Tests.Make;
using Activity = System.Activities.Activity;

namespace Super.CodingAgents.Activities.Tests;

/// <summary>A folder with work, and the stand-in for an agent. The prompt tells it what to do.</summary>
internal sealed class Agent : IDisposable
{
    internal const string Key = "synthetic-key-4711", Session = "550e8400-e29b-41d4-a716-446655440000";
    internal static readonly string Program = Path.GetFullPath(typeof(Agent).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(item => item.Key == "TestAgent").Value!) + (OperatingSystem.IsWindows() ? ".exe" : "");
    // The clean environment has no variable that says where .NET is installed.
    internal static readonly string Runtime = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("super-agent-tests-");

    internal string Work => Path.GetFullPath(_folder.CreateSubdirectory("work").FullName);
    internal string File(string name) => Path.Combine(_folder.FullName, name);

    internal string Script(string[]? lines = null, int exit = 0, string? error = null, string? child = null, bool session = false, bool wait = false,
        int longLine = 0, string? note = null) => JsonSerializer.Serialize(new
        {
            Log = File("log.json"), Lines = lines, Exit = exit, Error = error, Child = child == null ? null : File(child), Session = session, Wait = wait, LongLine = longLine, Note = note
        });

    internal CodingAgentScope Scope(CodingAgent agent, params Activity[] body)
    {
        var steps = new Sequence { DisplayName = "Body" };
        foreach (var step in body) steps.Activities.Add(step);
        return new()
        {
            Agent = agent, WorkingFolder = Work, Program = Program, ApiKey = In(Job.Secret(Key)), Body = new() { Handler = steps },
            EnvironmentVariables = In(new Dictionary<string, string> { ["DOTNET_ROOT"] = Runtime })
        };
    }

    /// <summary>What the program received: arguments, folder, prompt, schema and variables.</summary>
    internal JsonElement Received => JsonSerializer.Deserialize<JsonElement>(System.IO.File.ReadAllText(File("log.json")));
    internal bool Started => System.IO.File.Exists(File("log.json"));
    internal string[] Arguments => [.. Received.GetProperty("arguments").EnumerateArray().Select(item => item.GetString()!)];

    internal string? Variable(string name) => Received.GetProperty("variables").TryGetProperty(name, out var value) ? value.GetString() : null;

    /// <summary>The program and the one that it started.</summary>
    internal async Task<int[]> Processes(string file)
    {
        await Until(() => System.IO.File.Exists(File(file)));
        return System.IO.File.ReadAllText(File(file)).Split(' ').Select(int.Parse).ToArray();
    }

    internal static async Task Until(Func<bool> condition)
    {
        for (var limit = Stopwatch.StartNew(); !condition(); await Task.Delay(20))
            if (limit.Elapsed > TimeSpan.FromSeconds(30)) throw new TimeoutException();
    }

    internal static bool Runs(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited && process.ProcessName.Contains("Super", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return false; }
    }

    /// <summary>A junction on Windows, which needs no special right, and a symbolic link elsewhere.</summary>
    internal static string Link(string path, string target)
    {
        if (!OperatingSystem.IsWindows()) return Directory.CreateSymbolicLink(path, target).FullName;
        using var command = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", path, target]) { RedirectStandardOutput = true })!;
        command.StandardOutput.ReadToEnd();
        command.WaitForExit();
        return command.ExitCode == 0 ? path : throw new IOException("Cannot create a junction.");
    }

    /// <summary>Removes a link and nothing behind it, also if it leads nowhere.</summary>
    internal static void Unlink(string link)
    {
        if (OperatingSystem.IsWindows()) Directory.Delete(link);
        else System.IO.File.Delete(link);
    }

    public void Dispose()
    {
        try { _folder.Delete(recursive: true); }
        // Windows can hold a file of a program that just ended.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The last line of Claude Code, with the fields of its documentation.</summary>
    internal static string Result(string text = "Done", string? structured = null, string subtype = "success", bool error = false, string? denied = null,
        decimal cost = 0.0125m, string session = Session)
    {
        var message = new Dictionary<string, object?>
        {
            ["type"] = "result", ["subtype"] = subtype, ["session_id"] = session, ["is_error"] = error, ["num_turns"] = 3, ["result"] = text,
            ["total_cost_usd"] = cost, ["permission_denials"] = denied == null ? [] : new[] { new { tool_name = denied, tool_use_id = "1" } },
            ["usage"] = new { input_tokens = 10, cache_creation_input_tokens = 200, cache_read_input_tokens = 3000, output_tokens = 40 }
        };
        if (structured != null) message["structured_output"] = JsonSerializer.Deserialize<JsonElement>(structured);
        return JsonSerializer.Serialize(message);
    }

    /// <summary>The last line of Claude Code after a crash. Its zeros say nothing.</summary>
    internal static string Crash(string session = Session) => JsonSerializer.Serialize(new
    {
        type = "result", subtype = "error_during_execution", session_id = session, is_error = true, num_turns = 0, total_cost_usd = 0, errors = new[] { "Crash" },
        usage = new { input_tokens = 0, cache_creation_input_tokens = 0, cache_read_input_tokens = 0, output_tokens = 0 }
    });

    internal static string Init => $$"""{"type":"system","subtype":"init","session_id":"{{Session}}","model":"claude-example-1"}""";

    /// <summary>The lines of a Codex run, with the fields of its documentation.</summary>
    internal static string[] Codex(string answer) =>
    [
        $$"""{"type":"thread.started","thread_id":"{{Session}}"}""", """{"type":"turn.started"}""",
        """{"type":"item.completed","item":{"id":"item_1","type":"agent_message","text":"I look first."}}""",
        """{"type":"item.completed","item":{"id":"item_2","type":"command_execution","command":"rm x","status":"declined"}}""",
        """{"type":"error","message":"Reconnecting"}""",
        JsonSerializer.Serialize(new { type = "item.completed", item = new { id = "item_3", type = "agent_message", text = answer } }),
        """{"type":"turn.completed","usage":{"input_tokens":500,"cached_input_tokens":400,"output_tokens":60,"reasoning_output_tokens":20}}"""
    ];
}
