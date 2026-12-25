using System.Globalization;
using System.Text.Json;
using Super.Orchestrator;

namespace Super.Siem.Activities;

/// <summary>
/// How far one list was forwarded. Everything before <see cref="To"/> has reached every destination, except records that
/// Orchestrator stores late. Each run therefore reads a little more and leaves out what the last one has sent.
/// </summary>
internal sealed record OrchestratorCheckpoint(DateTimeOffset To, IReadOnlySet<string> Sent)
{
    /// <summary>Keeps the asset below 300 KB. Orchestrator allows a text of 1,000,000 characters.</summary>
    internal const int MaxSent = 10_000;
    private const int Version = 1;

    /// <summary>Reads the text of the asset. Null if no run has written it yet.</summary>
    internal static OrchestratorCheckpoint? Parse(string text, string stream)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim() == "{}") return null;
        Stored? stored;
        try { stored = JsonSerializer.Deserialize<Stored>(text); }
        catch (JsonException) { stored = null; }
        if (stored is not { Version: Version, Sent: not null } || !DateTimeOffset.TryParseExact(stored.To, "yyyy-MM-dd'T'HH:mm:ss'Z'",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var to))
            throw new InvalidOperationException("The checkpoint asset holds a text that is not a checkpoint. " +
                "Correct the name of the asset, or set its value to {} to start again.");
        if (stored.Stream != stream)
            throw new InvalidOperationException("The checkpoint asset belongs to another source, folder or Orchestrator. Use one asset for each.");
        return new(to, stored.Sent.ToHashSet(StringComparer.Ordinal));
    }

    internal string Write(string stream) => JsonSerializer.Serialize(new Stored(Version, stream,
        To.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), [.. Sent]));

    private sealed record Stored(int Version, string Stream, string To, string[] Sent);
}
