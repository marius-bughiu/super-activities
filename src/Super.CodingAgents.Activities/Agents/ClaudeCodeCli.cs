using System.Globalization;
using System.Text.Json;

namespace Super.CodingAgents.Activities;

/// <summary>claude -p, as in https://code.claude.com/docs/en/headless and https://code.claude.com/docs/en/cli-reference.</summary>
internal sealed class ClaudeCodeCli : AgentCli
{
    internal override string Name => "Claude Code";
    internal override string Provider => "anthropic";
    internal override string Program => "claude";
    internal override string KeyVariable => "ANTHROPIC_API_KEY";
    internal override bool HasLimits => true;
    internal override bool SchemaFromFile => false;
    internal override IReadOnlyDictionary<string, string> Defaults { get; } = new Dictionary<string, string>
    {
        // An agent that updates itself is no longer the version that somebody reviewed.
        ["DISABLE_AUTOUPDATER"] = "1", ["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1"
    };

    internal override IReadOnlyList<string> Arguments(AgentRequest request, string? schema)
    {
        bool edits = request.Access == CodingAgentAccess.EditFiles;
        var arguments = new List<string>
        {
            // Without "--bare" and "user", the folder could bring hooks, MCP servers and permissions of its own.
            "--bare", "-p", "--output-format", "stream-json", "--verbose", "--setting-sources", "user", "--strict-mcp-config",
            // A prompt that starts with a slash is text and not a command.
            "--disable-slash-commands",
            // No tool of this list runs a program or opens an address.
            "--tools", edits ? "Read,Glob,Grep,Edit,Write" : "Read,Glob,Grep",
            "--permission-mode", edits ? "acceptEdits" : "dontAsk"
        };
        if (request.Model != null) arguments.AddRange(["--model", request.Model]);
        if (request.MaxTurns is { } turns) arguments.AddRange(["--max-turns", turns.ToString(CultureInfo.InvariantCulture)]);
        if (request.MaxCostUsd is { } cost) arguments.AddRange(["--max-budget-usd", cost.ToString(CultureInfo.InvariantCulture)]);
        if (schema != null) arguments.AddRange(["--json-schema", schema]);
        if (request.Session != null) arguments.AddRange(["--resume", request.Session]);
        if (!request.KeepSession) arguments.Add("--no-session-persistence");
        return arguments;
    }

    internal override void Read(JsonElement message, AgentAnswer answer)
    {
        switch (Text(message, "type"))
        {
            case "system" when Text(message, "subtype") == "init":
                answer.Model = Text(message, "model") ?? answer.Model;
                answer.SessionId = Text(message, "session_id") ?? answer.SessionId;
                break;
            // Another one can follow. The last one has the final text.
            case "result":
                ReadResult(message, answer);
                break;
        }
    }

    private static void ReadResult(JsonElement message, AgentAnswer answer)
    {
        var subtype = Text(message, "subtype");
        // After a crash the costs and the tokens can be zero, which then says nothing.
        bool crashed = subtype == "error_during_execution";
        answer.Finished = true;
        answer.SessionId = Text(message, "session_id") ?? answer.SessionId;
        answer.Text = Text(message, "result");
        answer.Structured = message.TryGetProperty("structured_output", out var structured) && structured.ValueKind != JsonValueKind.Null
            ? structured.GetRawText() : null;
        if (Object(message, "usage") is { } usage)
        {
            // The API counts cached tokens apart from the others.
            answer.InputTokens = Known(Tokens(usage, "input_tokens", "cache_creation_input_tokens", "cache_read_input_tokens")) ?? answer.InputTokens;
            answer.OutputTokens = Known(Tokens(usage, "output_tokens")) ?? answer.OutputTokens;
        }
        if (message.TryGetProperty("total_cost_usd", out var cost) && cost.ValueKind == JsonValueKind.Number && cost.TryGetDecimal(out var amount) &&
            (amount > 0 || amount == 0 && !crashed && answer.CostUsd == null))
            answer.CostUsd = amount;
        foreach (var denial in Items(message, "permission_denials"))
            if (Text(denial, "tool_name") is { Length: > 0 and <= 128 } tool) answer.DeniedTools.Add(tool);

        // A failed request to the API is a "success" with this flag.
        bool failed = subtype != "success" || !message.TryGetProperty("is_error", out var flag) || flag.ValueKind != JsonValueKind.False;
        answer.ErrorCode = !failed ? null : subtype is null or "success" ? "api_error" : subtype;
        answer.ErrorText = !failed ? null : answer.Text ?? string.Join("\n", Items(message, "errors")
            .Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()));

        long? Known(long? count) => crashed && count == 0 ? null : count;
    }
}
