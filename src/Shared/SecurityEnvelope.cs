using System.Globalization;
using System.Text.Json.Nodes;

namespace Super.Shared;

// The fields that every record of the docs/telemetry/security schema starts with. The Security Event
// Forwarder and the CLI compile this file, so both write the same envelope.
internal static class SecurityEnvelope
{
    internal const string Prefix = "io.github.marius_bughiu.super.";
    // Version of the shared telemetry conventions, not of the record schema.
    internal const string TelemetryVersion = "1.2.0";
    private const string Security = Prefix + "security.";
    internal const string Event = Security + "event";
    internal const string Outcome = Security + "outcome";

    internal static JsonObject Create(DateTime time, string kind, int category, string outcome, string version) => new()
    {
        // Keep the time and the routing fields first. Some collectors look for them near the start of a line.
        // A fixed number of decimals also lets the text sort by time.
        [Security + "time"] = time.ToString("O", CultureInfo.InvariantCulture),
        [Security + "id"] = Guid.NewGuid(),
        [Event] = kind,
        [Security + "category_uid"] = category,
        [Outcome] = outcome,
        [Security + "version"] = version,
        [Prefix + "schema.version"] = TelemetryVersion
    };
}
