using System.Text.Json;

namespace Super.CodingAgents.Activities;

/// <summary>codex exec, as in https://learn.chatgpt.com/docs/non-interactive-mode.</summary>
internal sealed class CodexCli : AgentCli
{
    internal override string Name => "Codex";
    internal override string Provider => "openai";
    internal override string Program => "codex";
    internal override string KeyVariable => "CODEX_API_KEY";
    internal override bool HasLimits => false;
    internal override bool SchemaFromFile => true;

    internal override IReadOnlyList<string> Arguments(AgentRequest request, string? schema)
    {
        var arguments = new List<string>
        {
            "exec", "--json", "--color", "never",
            // A continued session would otherwise work in the folder of its first run.
            "-C", request.Folder,
            "--sandbox", request.Access == CodingAgentAccess.EditFiles ? "workspace-write" : "read-only",
            // The scope names the folder, so it needs no Git repository. Without the settings of the user no folder is
            // trusted, and Codex then ignores the settings, hooks and MCP servers in it.
            "--skip-git-repo-check", "--ignore-user-config", "--ignore-rules",
            // Values without quotes, because cmd.exe can run Codex on Windows. "never" refuses what needs an approval.
            "-c", "approval_policy=never", "-c", "web_search=disabled", "-c", "project_doc_max_bytes=0",
            // The connectors of a ChatGPT account reach mail and documents outside this machine.
            "-c", "features.apps=false",
            // The commands of the agent do not get its API key.
            "-c", "shell_environment_policy.inherit=core", "-c", "shell_environment_policy.ignore_default_excludes=false",
            "-c", "check_for_update_on_startup=false"
        };
        if (request.Model != null) arguments.AddRange(["--model", request.Model]);
        if (schema != null) arguments.AddRange(["--output-schema", schema]);
        if (!request.KeepSession) arguments.Add("--ephemeral");
        if (request.Session != null) arguments.AddRange(["resume", request.Session]);
        arguments.Add("-");
        return arguments;
    }

    internal override void Read(JsonElement message, AgentAnswer answer)
    {
        switch (Text(message, "type"))
        {
            case "thread.started":
                answer.SessionId = Text(message, "thread_id") ?? answer.SessionId;
                break;
            case "item.completed" when Object(message, "item") is { } item:
                // The last message is the answer. Earlier ones say what the agent does next.
                if (Text(item, "type") == "agent_message") answer.Text = Text(item, "text") ?? answer.Text;
                if (Text(item, "type") == "command_execution" && Text(item, "status") == "declined") answer.DeniedTools.Add("command_execution");
                break;
            case "turn.completed":
                answer.Finished = true;
                if (Object(message, "usage") is not { } usage) break;
                // The count of cached tokens is a part of the first number.
                answer.InputTokens = Tokens(usage, "input_tokens") ?? answer.InputTokens;
                answer.OutputTokens = Tokens(usage, "output_tokens") ?? answer.OutputTokens;
                break;
            case "turn.failed":
                answer.ErrorCode = "turn_failed";
                if (Object(message, "error") is { } error) answer.ErrorText = Text(error, "message") ?? answer.ErrorText;
                break;
            // Codex also reports an attempt that it repeats this way, so this alone is no failure.
            case "error":
                answer.ErrorText = Text(message, "message") ?? answer.ErrorText;
                break;
        }
    }
}
