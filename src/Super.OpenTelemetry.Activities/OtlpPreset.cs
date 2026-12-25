using System.Text.Json;
using Super.Extensions;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;

namespace Super.OpenTelemetry.Activities;

internal enum OtlpSignal { Traces, Metrics, Logs }

/// <summary>
/// What a backend documents about OTLP, read from Resources/Presets.json. A signal without an entry is not accepted.
/// The file also holds an example address, the sources and the open points that the guide repeats.
/// </summary>
internal sealed record OtlpPreset(
    string Name,
    // The address without any setting. Only for one that fits everybody.
    string? Endpoint,
    OtlpPreset.KeyHeader? Key,
    OtlpPreset.Accepted? Traces,
    OtlpPreset.Accepted? Metrics,
    OtlpPreset.Accepted? Logs,
    // End of the host names that need a sign-in that this package does not have.
    string? RefusedHost,
    // What to do if the address is missing or refused.
    string? Hint)
{
    // A pair is a user and a token with a colon between them. It is sent as Base64.
    internal sealed record KeyHeader(string Header, string Format, bool Pair);

    internal sealed record Accepted(
        // Below the base address. Null means the standard path.
        string? Path,
        // For metrics, in the words of OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE.
        string? Temporality,
        // The documented limit of one request before compression. Tests compare it with OtlpRequest.MaxBytes.
        long? MaxBytes,
        Dictionary<string, string>? Headers);

    private sealed record Document(OtlpPreset[] Presets);

    internal static readonly IReadOnlyList<OtlpPreset> All = Load();
    internal static OtlpPreset Generic => All[0];

    internal Accepted? For(OtlpSignal signal) => signal switch
    {
        OtlpSignal.Traces => Traces,
        OtlpSignal.Metrics => Metrics,
        _ => Logs,
    };

    /// <summary>The path of a signal that the backend accepts.</summary>
    internal string PathOf(OtlpSignal signal) => For(signal)?.Path ?? StandardPath(signal);

    internal static string StandardPath(OtlpSignal signal) => "v1/" + signal.ToString().ToLowerInvariant();

    /// <summary>The preset of the run. Null if the name is unknown, because a guess could send data to the wrong place.</summary>
    internal static OtlpPreset? Read(RunConfiguration run, Action<string> warn)
    {
        // Case and spaces do not matter, so a variable can say GrafanaCloud.
        var name = run.Resolve(Keys.Preset)?.GetValue().Replace(" ", "");
        if (string.IsNullOrWhiteSpace(name)) return Generic;
        var preset = All.FirstOrDefault(preset => preset.Name.Replace(" ", "").Equals(name, StringComparison.OrdinalIgnoreCase));
        if (preset == null)
            warn($"OpenTelemetry is dormant. The preset must be one of {string.Join(", ", All.Select(static known => known.Name))}.");
        return preset;
    }

    private static OtlpPreset[] Load()
    {
        using var stream = typeof(OtlpPreset).Assembly.GetManifestResourceStream("Super.OpenTelemetry.Activities.Resources.Presets.json")!;
        return JsonSerializer.Deserialize<Document>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Presets;
    }
}
