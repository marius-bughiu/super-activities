using System.Text.Json;
using System.Text.Json.Nodes;

namespace Super.Cli.Guard;

/// <summary>One shell call that an agent announces. Command is null when the tool runs no shell command.</summary>
internal sealed record AgentCall(string? Command, bool? PowerShell, string? Session, string? CallId, string? Folder);

/// <summary>
/// Payload and answer of the hook that each agent runs before a tool call. docs/agent-guard.md lists the
/// documentation and the date behind each format.
/// </summary>
internal sealed record AgentHook(string Name, string Event, string[] Bash, string[] PowerShell, string[] EitherShell, bool CanAsk)
{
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
            if (announced != null && !announced.Equals(Event, StringComparison.OrdinalIgnoreCase)) throw Invalid();

            bool nested = Name == "antigravity";
            var call = nested ? Object(root, "toolCall") : root;
            string tool = Text(call, nested ? "name" : "tool_name") ?? Text(call, "toolName") ?? throw Invalid();
            string? session = Text(root, "session_id") ?? Text(root, "sessionId") ?? Text(root, "conversationId");
            string? id = Text(root, "tool_use_id") ?? (nested ? Text(call, "id") : null);
            string? folder = Text(root, "cwd");

            bool? powerShell = PowerShell.Contains(tool) ? true : Bash.Contains(tool) ? false : null;
            if (powerShell == null && !EitherShell.Contains(tool)) return new(null, null, session, id, folder);
            string field = nested ? "CommandLine" : "command";
            return new(Arguments(call, nested, field) ?? throw Invalid(), powerShell, session, id, folder);
        }
        catch (JsonException) { throw Invalid(); }

        static InvalidDataException Invalid() => new("The hook input does not have the documented format.");
        static string? Text(JsonElement value, string name) =>
            value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
        static JsonElement Object(JsonElement value, string name) =>
            value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.Object ? item : throw Invalid();

        string? Arguments(JsonElement call, bool nested, string field)
        {
            if (nested) return Text(Object(call, "args"), field);
            if (call.TryGetProperty("tool_input", out var input) || call.TryGetProperty("toolArgs", out input))
            {
                if (input.ValueKind == JsonValueKind.Object) return Text(input, field);
                // Copilot documents this value as unknown. It can arrive as JSON text.
                if (input.ValueKind != JsonValueKind.String) return null;
                using var text = JsonDocument.Parse(input.GetString()!, new() { AllowDuplicateProperties = false });
                return text.RootElement.ValueKind == JsonValueKind.Object ? Text(text.RootElement, field) : null;
            }
            return null;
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
