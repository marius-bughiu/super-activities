using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Cli.Guard;
using Super.Json.Activities;
using Xunit;

namespace Super.Cli.Tests.Guard;

/// <summary>A private audit folder, and calls of the command with the payload of each agent.</summary>
public sealed class GuardFolder : IDisposable
{
    internal string Root { get; } = Directory.CreateTempSubdirectory("super-guard-").FullName;
    internal string Audit => Path.Combine(Root, "audit");

    internal static string File(string name) => Path.Combine(AppContext.BaseDirectory, "guard", name);

    internal string Policy(string json)
    {
        string path = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".json");
        System.IO.File.WriteAllText(path, json);
        return path;
    }

    internal static string Payload(string agent, string command, string? tool = null, string? folder = null)
    {
        folder ??= Path.GetTempPath();
        JsonObject arguments = new() { ["command"] = command };
        return (agent switch
        {
            "copilot-cli" => new JsonObject
            {
                ["sessionId"] = "session-1", ["timestamp"] = 1, ["cwd"] = folder, ["toolName"] = tool ?? "bash",
                ["toolArgs"] = arguments.ToJsonString()
            },
            "antigravity" => new JsonObject
            {
                ["conversationId"] = "session-1", ["cwd"] = folder, ["hookEventName"] = "PreToolUse", ["stepIdx"] = 1,
                ["toolCall"] = new JsonObject
                {
                    ["id"] = "call-1", ["name"] = tool ?? "run_command", ["args"] = new JsonObject { ["CommandLine"] = command }
                }
            },
            _ => new JsonObject
            {
                ["session_id"] = "session-1", ["cwd"] = folder,
                ["hook_event_name"] = agent == "gemini-cli" ? "BeforeTool" : "PreToolUse",
                ["tool_name"] = tool ?? (agent == "gemini-cli" ? "run_shell_command" : "Bash"), ["tool_input"] = arguments,
                ["tool_use_id"] = "call-1"
            }
        }).ToJsonString();
    }

    internal string Send(string payload, string agent = "claude-code", string? policy = null)
    {
        string[] args = ["guard", "--agent", agent, "--audit", Audit, .. policy == null ? Array.Empty<string>() : ["--policy", policy]];
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, GuardCommand.Run(args, new MemoryStream(Encoding.UTF8.GetBytes(payload)), output, error));
        Assert.Empty(error.ToString());
        return output.ToString().Trim();
    }

    /// <summary>The decision for one command line, read from the answer. An empty answer is "none".</summary>
    internal string Decide(string command, string agent = "claude-code", string? policy = null, string? tool = null) =>
        Decision(Send(Payload(agent, command, tool), agent, policy));

    internal static string Decision(string answer)
    {
        if (answer.Length == 0) return "none";
        var json = JsonNode.Parse(answer)!;
        return (json["hookSpecificOutput"]?["permissionDecision"] ?? json["permissionDecision"] ?? json["decision"])!.GetValue<string>();
    }

    /// <summary>The audit records without the common prefix of their names. Each one is checked against every published schema.</summary>
    internal List<Dictionary<string, string>> Records()
    {
        if (!Directory.Exists(Audit)) return [];
        var lines = Directory.GetFiles(Audit).SelectMany(System.IO.File.ReadAllLines).ToArray();
        Assert.All(lines, Validate);
        return lines.Select(line => JsonDocument.Parse(line).RootElement.EnumerateObject()
            .ToDictionary(field => field.Name.Replace("io.github.marius_bughiu.super.", ""), field => field.Value.ToString())).ToList();
    }

    internal static void Validate(string json)
    {
        foreach (string version in new[] { "1.0.0", "1.1.0", "1.2.0" })
            Assert.Empty(JsonSchemaValidator.Validate(json, System.IO.File.ReadAllText(File(version + ".schema.json"))));
        // The schema leaves room for later versions. This producer writes only what its version defines.
        var known = JsonNode.Parse(System.IO.File.ReadAllText(File("1.2.0.schema.json")))!["properties"]!.AsObject();
        Assert.All(JsonNode.Parse(json)!.AsObject(), field => Assert.True(known.ContainsKey(field.Key), field.Key));
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
