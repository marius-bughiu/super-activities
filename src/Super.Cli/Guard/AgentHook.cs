using System.Text.Json;
using System.Text.Json.Nodes;

namespace Super.Cli.Guard;

/// <summary>One shell call that an agent announces. Command is null when the tool runs no shell command.</summary>
internal sealed record AgentCall(string? Command, bool? PowerShell, string? Session, string? CallId, string? Folder, bool CanAsk = true);

/// <summary>
/// Payload and answer of the hook that each agent runs before a tool call. docs/agent-guard.md lists the
/// documentation and the date behind each format.
/// </summary>
internal sealed record AgentHook(string Name, string Event, string[] Bash, string[] PowerShell, string[] EitherShell, bool CanAsk)
{
    // Claude Code runs the commands that a skill or a slash command inserts before it starts. This hook can only block them,
    // and it takes the answer of the other event.
    internal const string SkillEvent = "PreSkillShellCommand";

    internal static readonly AgentHook[] All =
    [
        new("claude-code", "PreToolUse", ["Bash", "Monitor"], ["PowerShell"], [], CanAsk: true),
        // Codex runs the command when a hook answers ask.
        new("codex", "PreToolUse", [], [], ["Bash"], CanAsk: false),
        // Copilot turns ask into deny by itself in autopilot and in the cloud agent.
        new("copilot-cli", "preToolUse", ["bash"], ["powershell"], ["Bash"], CanAsk: true),
        new("gemini-cli", "BeforeTool", [], [], ["run_shell_command"], CanAsk: false),
        new("antigravity", "PreToolUse", [], [], ["run_command"], CanAsk: true)
    ];

    /// <exception cref="InvalidDataException">The payload is not the one that this agent documents.</exception>
    internal AgentCall Read(ReadOnlyMemory<byte> payload)
    {
        try
        {
            using var json = JsonDocument.Parse(payload, new() { AllowDuplicateProperties = false });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Invalid();
            string? announced = Text(root, "hook_event_name") ?? Text(root, "hookEventName");
            bool skill = Name == "claude-code" && announced == SkillEvent;
            if (announced != null && !skill && !announced.Equals(Event, StringComparison.OrdinalIgnoreCase)) throw Invalid();

            bool nested = Name == "antigravity";
            var call = nested ? Object(root, "toolCall") : root;
            string tool = Text(call, nested ? "name" : "tool_name") ?? Text(call, "toolName") ?? throw Invalid();
            string? session = Text(root, "session_id") ?? Text(root, "sessionId") ?? Text(root, "conversationId");
            string? id = Text(root, "tool_use_id") ?? (nested ? Text(call, "id") : null);
            string? folder = Text(root, "cwd");

            bool? powerShell = PowerShell.Contains(tool) ? true : Bash.Contains(tool) ? false : null;
            if (powerShell == null && !EitherShell.Contains(tool)) return new(null, null, session, id, folder);
            string field = nested ? "CommandLine" : "command";
            var arguments = nested ? Object(call, "args") : Arguments(call);
            // This tool can also watch a WebSocket. It runs no command then.
            if (tool == "Monitor" && !arguments.TryGetProperty(field, out _) && arguments.TryGetProperty("ws", out _)) return new(null, null, session, id, folder);
            return new(Text(arguments, field) ?? throw Invalid(), powerShell, session, id, folder, CanAsk: !skill);
        }
        catch (JsonException) { throw Invalid(); }

        static InvalidDataException Invalid() => new("The hook input does not have the documented format.");
        static string? Text(JsonElement value, string name) =>
            value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
        static JsonElement Object(JsonElement value, string name) =>
            value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.Object ? item : throw Invalid();

        static JsonElement Arguments(JsonElement call)
        {
            if (!call.TryGetProperty("tool_input", out var input) && !call.TryGetProperty("toolArgs", out input)) throw Invalid();
            if (input.ValueKind == JsonValueKind.String)
            {
                // Copilot documents this value as unknown. It can arrive as JSON text.
                using var text = JsonDocument.Parse(input.GetString()!, new() { AllowDuplicateProperties = false });
                input = text.RootElement.Clone();
            }
            return input.ValueKind == JsonValueKind.Object ? input : throw Invalid();
        }
    }

    /// <summary>The answer on standard output, or null when the agent expects none.</summary>
    internal string? Write(Decision decision, string reason)
    {
        string word = decision.ToString().ToLowerInvariant();
        JsonObject? answer = Name switch
        {
            // An empty answer is invalid there. Its allow keeps the normal permission checks, and its ask
            // stays silent after an earlier "Always Allow".
            "antigravity" => new()
            {
                ["decision"] = decision switch { Decision.None => "allow", Decision.Ask => "force_ask", _ => word }, ["reason"] = reason
            },
            _ when decision == Decision.None => null,
            "gemini-cli" => new() { ["decision"] = word, ["reason"] = reason },
            "copilot-cli" => new() { ["permissionDecision"] = word, ["permissionDecisionReason"] = reason },
            // Codex documents allow only together with a changed command.
            "codex" when decision == Decision.Allow => null,
            _ => new()
            {
                ["hookSpecificOutput"] = new JsonObject
                {
                    ["hookEventName"] = Event,
                    ["permissionDecision"] = word,
                    ["permissionDecisionReason"] = reason
                }
            }
        };
        return answer?.ToJsonString();
    }
}
