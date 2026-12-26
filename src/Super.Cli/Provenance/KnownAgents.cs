using System.Text.Json;
using System.Text.Json.Serialization;
using Super.Cli.Dependencies;

namespace Super.Cli.Provenance;

/// <summary>What one agent writes into a commit. Names are safe to match anywhere, aliases only for a reviewer.</summary>
internal sealed record KnownAgent(string Id, string[] Emails, string[] Names, string[] Aliases, string[] Trailers, string Source, string Checked, string Note)
{
    public string[] Lines { get; init; } = [];
}

/// <summary>Finds the coding agent that a commit or a reviewer names. The names are data in known-agents.json.</summary>
internal static class KnownAgents
{
    internal static KnownAgent[] All { get; } = JsonSerializer.Deserialize<KnownAgent[]>(Policy.Resource("known-agents.json"),
        new JsonSerializerOptions(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true })!;

    // Any value of these stands for an agent, also for one that the table does not know.
    private static readonly string[] Marks = ["Assisted-by", "Generated-by"];
    // Somebody who reviewed or tested did not write the change.
    private static readonly string[] People = ["Co-authored-by", "Co-developed-by", "Signed-off-by"];
    private static readonly string[] Generic = ["ai", "ai *", "llm", "agent", "coding agent", "bot", "*[bot]", "none", "n/a", "tbd", "todo"];

    /// <summary>The agents that wrote or helped with a commit. The first one stands for all in a report. A name can repeat.</summary>
    internal static IEnumerable<string> In(GitCommit commit)
    {
        if (Person(commit.Author) is { } author) yield return author;
        if (Person(commit.Committer) is { } committer) yield return committer;
        // A squash merge can carry the trailers of its commits in the middle of the message. So every line counts.
        string[] lines = commit.Message.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (All.FirstOrDefault(agent => agent.Lines.Any(text => line.Contains(text, StringComparison.OrdinalIgnoreCase))) is { } made) yield return made.Id;
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string key = line[..colon].TrimEnd(), value = line[(colon + 1)..].Trim();
            // Git lets a value go on in the next line.
            if (i + 1 < lines.Length && lines[i + 1] is [' ' or '\t', ..] next) value = (value + " " + next.Trim()).Trim();
            if (All.FirstOrDefault(agent => agent.Trailers.Any(trailer => IsTrailer(trailer, key, value))) is { } known) yield return known.Id;
            if (People.Contains(key, StringComparer.OrdinalIgnoreCase) && Person(value) is { } named) yield return named;
            if (value.Length != 0 && Marks.Contains(key, StringComparer.OrdinalIgnoreCase)) yield return Marked(value);
        }
    }

    private static bool IsTrailer(string trailer, string key, string value)
    {
        int colon = trailer.IndexOf(':');
        return colon < 0 ? value.Length != 0 && trailer.Equals(key, StringComparison.OrdinalIgnoreCase)
            : trailer[..colon].Equals(key, StringComparison.OrdinalIgnoreCase) && value.StartsWith(trailer[(colon + 1)..].Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The agent in "Name &lt;address&gt;", or null.</summary>
    private static string? Person(string identity)
    {
        var (name, email) = Split(identity);
        return All.FirstOrDefault(agent => Policy.MatchesAny(agent.Emails, email) || Policy.MatchesAny(agent.Names, name))?.Id;
    }

    private static (string Name, string Email) Split(string identity)
    {
        int start = identity.LastIndexOf('<'), end = identity.LastIndexOf('>');
        return start < 0 || end < start ? (identity.Trim(), "") : (identity[..start].Trim(), identity[(start + 1)..end].Trim());
    }

    // The Linux kernel used AGENT:MODEL until August 2026, and Apache uses NAME VERSION.
    private static string Marked(string value)
    {
        string name = value.Split(':', 2)[0].Trim();
        return (Find(name) ?? Find(name.Split(' ')[0]) ?? Find(Split(value).Email))?.Id ?? (name.Length == 0 ? "unnamed" : name);
    }

    private static KnownAgent? Find(string text) => text.Length == 0 ? null : All.FirstOrDefault(agent => agent.Id.Equals(text, StringComparison.OrdinalIgnoreCase)
        || Policy.MatchesAny(agent.Names, text) || Policy.MatchesAny(agent.Aliases, text) || Policy.MatchesAny(agent.Emails, text));

    /// <summary>What can name an agent in "Name &lt;address&gt;" or "agent:model".</summary>
    internal static IEnumerable<string> Parts(string identity)
    {
        var (name, email) = Split(identity);
        return new[] { name, email, name.Split(':')[0].Trim() }.Where(part => part.Length != 0);
    }

    /// <summary>True if a reviewer is an agent or a placeholder.</summary>
    internal static bool IsNoPerson(string reviewer) => Parts(reviewer).Any(part => Find(part) != null || Policy.MatchesAny(Generic, part));
}
