using System.Text.Json;

namespace Super.CodingAgents.Activities;

/// <summary>Everything that decides about one run, already checked.</summary>
internal sealed record AgentRequest(string Prompt, string Folder, CodingAgentAccess Access, string? Model = null, string? Schema = null,
    string? Session = null, bool KeepSession = false, int? MaxTurns = null, decimal? MaxCostUsd = null);

/// <summary>What an agent reported so far.</summary>
internal sealed class AgentAnswer
{
    internal string? Text { get; set; }
    internal string? Structured { get; set; }
    internal string? SessionId { get; set; }
    internal string? Model { get; set; }
    internal long? InputTokens { get; set; }
    internal long? OutputTokens { get; set; }
    internal decimal? CostUsd { get; set; }
    internal SortedSet<string> DeniedTools { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether the agent reported the end of its work.</summary>
    internal bool Finished { get; set; }
    internal string? ErrorCode { get; set; }
    internal string? ErrorText { get; set; }
}

/// <summary>The command line and the output of one agent. Both write one JSON object per line and take the prompt from standard input.</summary>
/// <remarks>docs/coding-agents-design.md names the version of the documentation behind each option.</remarks>
internal abstract class AgentCli
{
    internal abstract string Name { get; }
    internal abstract string Provider { get; }
    internal abstract string Program { get; }
    /// <summary>Variable from which the agent reads its API key.</summary>
    internal abstract string KeyVariable { get; }
    /// <summary>Whether the agent can end its own work after a number of turns or an amount.</summary>
    internal abstract bool HasLimits { get; }
    /// <summary>Whether the agent reads the JSON Schema from a file instead of an argument.</summary>
    internal abstract bool SchemaFromFile { get; }
    /// <summary>Variables that apply unless the workflow sets them.</summary>
    internal virtual IReadOnlyDictionary<string, string> Defaults { get; } = new Dictionary<string, string>();

    internal static AgentCli For(CodingAgent agent) => agent switch
    {
        CodingAgent.ClaudeCode => new ClaudeCodeCli(),
        CodingAgent.Codex => new CodexCli(),
        _ => throw new CodingAgentException("Choose Claude Code or Codex as the agent.")
    };

    /// <param name="request">The run.</param>
    /// <param name="schema">The JSON Schema, or the path of its file if the agent wants one.</param>
    internal abstract IReadOnlyList<string> Arguments(AgentRequest request, string? schema);

    /// <summary>Refuses a command line that Windows cannot start. Only the schema can be that long.</summary>
    internal static void CheckLength(string program, IEnumerable<string> arguments)
    {
        // .NET adds quotes around an argument, a backslash before each quote in it and more before other backslashes.
        long length = arguments.Prepend(program).Sum(argument => argument.Length + 3L + argument.Count(letter => letter is '"' or '\\'));
        if (length > 32_767) throw new CodingAgentException("The output schema is too long. Windows takes at most 32,767 characters " +
            "for all arguments of a program, and each quote counts twice. Shorten the schema.");
    }

    /// <summary>Takes one line of the output. Unknown messages and fields are normal in a newer version.</summary>
    internal abstract void Read(JsonElement message, AgentAnswer answer);

    private protected static string? Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private protected static JsonElement? Object(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    private protected static IEnumerable<JsonElement> Items(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray() : Enumerable.Empty<JsonElement>();

    /// <summary>The sum of the counts that the agent reports, or null if there is none.</summary>
    private protected static long? Tokens(JsonElement usage, params string[] names)
    {
        long? sum = null;
        foreach (var name in names)
            if (usage.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long count) &&
                count is >= 0 and <= uint.MaxValue * 1000L) sum = (sum ?? 0) + count;
        return sum;
    }
}
