using Super.Shared;

namespace Super.CodingAgents.Activities;

/// <summary>What a scope decided for the steps in it. They find it by its name.</summary>
/// <param name="Cli">The agent.</param>
/// <param name="File">Full path of its program.</param>
/// <param name="Folder">Full path of the working folder.</param>
/// <param name="Variables">Variables of the workflow for the agent, with its API key.</param>
/// <param name="Secrets">Values that must not appear in a log.</param>
internal sealed record CodingAgentSession(AgentCli Cli, string File, string Folder, IReadOnlyDictionary<string, string> Variables,
    IReadOnlyList<string> Secrets, CodingAgentAccess Access, TimeSpan Timeout, int? MaxTurns, decimal? MaxCostUsd, bool KeepSessions)
{
    internal const string Property = "Super.CodingAgents.Session";

    /// <summary>The whole environment of one run. The agent gets no other variable of the executor.</summary>
    internal Dictionary<string, string> Environment(string? traceParent, string? traceState)
    {
        var all = new Dictionary<string, string>(Cli.Defaults, Names);
        foreach (var (name, value) in Variables) all[name] = value;
        if (traceParent != null) all["TRACEPARENT"] = traceParent;
        if (!string.IsNullOrEmpty(traceState)) all["TRACESTATE"] = traceState;
        return ChildEnvironment.Create(all);
    }

    internal static StringComparer Names => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}
