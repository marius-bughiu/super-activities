using System.IO.Enumeration;
using System.Runtime.CompilerServices;
using System.Text.Json;
using UiPath.Activities.Api.Base;

namespace Super.Extensions;

/// <summary>Limits for automatic activity events. Counters and buffered events belong to the run.</summary>
internal sealed class VolumePolicy
{
    private const int OneDayMs = 86_400_000;
    internal const int DefaultBufferEvents = 4096;
    private sealed class Warning { internal int Reported; }
    private static readonly ConditionalWeakTable<IActivitiesSettingsReader, Warning> Warnings = new();
    private static readonly VolumePolicy Blocked = new() { Invalid = true, DefaultLevel = ActivityTelemetryLevel.Off };
    internal static readonly VolumePolicy Default = new();

    private string[] _include = [];
    private string[]? _exclude;

    private VolumePolicy() { }

    internal bool Invalid { get; private init; }
    internal bool Immediate => !Invalid && SuccessPercent == 100;
    internal ActivityTelemetryLevel DefaultLevel { get; private set; } = ActivityTelemetryLevel.Inherit;
    internal int? MaxDepth { get; private set; }
    internal int MinDurationMs { get; private set; }
    internal int SuccessPercent { get; private set; }
    internal int Slowest { get; private set; } = 10;
    internal int SlowRunMs { get; private set; } = 30_000;
    internal int BufferEvents { get; private set; } = DefaultBufferEvents;
    internal int BufferBytes { get; private set; } = 8_388_608;
    internal int PerJob { get; private set; } = 10_000;
    internal int PerMinute { get; private set; } = 5000;
    internal int FlushIntervalMs { get; private set; } = 60_000;
    internal int FallbackPercent { get; private set; }

    // The dispatcher enforces the effective activity level separately, even for faults.
    internal bool Allows(string typeName, bool root, int? depth, TimeSpan? duration, bool faulted)
    {
        if (Invalid) return false;
        if (faulted) return true;
        if (_include.Length > 0 && !Matches(_include, typeName)) return false;
        if (_exclude == null)
        {
            if (!root && typeName == "System.Activities.Statements.Sequence") return false;
        }
        else if (Matches(_exclude, typeName)) return false;
        if (root) return true;
        if (MaxDepth is int maximum && (depth == null || depth.Value > maximum)) return false;
        return MinDurationMs == 0 || duration?.TotalMilliseconds >= MinDurationMs;
    }

    private static bool Matches(string[] patterns, string typeName)
    {
        // The full name of a generic activity ends with its type arguments in brackets. Match without them too.
        int end = typeName.IndexOf('[');
        foreach (var pattern in patterns)
            if (FileSystemName.MatchesSimpleExpression(pattern, typeName, ignoreCase: false) || end > 0 &&
                FileSystemName.MatchesSimpleExpression(pattern, typeName.AsSpan(0, end), ignoreCase: false)) return true;
        return false;
    }

    internal static VolumePolicy Read(IActivitiesSettingsReader? settings)
    {
        if (settings == null) return Default;
        try
        {
            return settings.TryGetValue(SuperExtensionsSettingKeys.VolumePolicy, out string json) ? Parse(json) : Default;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // A failed asset or vetoed configuration already follows the attach failure policy.
            // Never disclose a policy, a provider exception or any part of the JSON in diagnostics.
            if (settings is not RunConfiguration { Failed: true } &&
                Interlocked.Exchange(ref Warnings.GetValue(settings, static _ => new()).Reported, 1) == 0)
            {
                var host = settings is RunConfiguration run ? run.Runtime : RuntimeScope.Host;
                RunHealth.WarnPolicy(settings, host, "Cannot read Volume policy. Automatic activity telemetry is off for this run.");
            }
            return Blocked;
        }
    }

    internal static string Validate(string? json)
    {
        if (json != null && RedactionSettings.IsAsset(json)) return string.Empty;
        try { Parse(json); return string.Empty; }
        catch (FormatException ex) { return ex.Message; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return "Enter a volume policy JSON object or asset:Name.";
        }
    }

    internal static VolumePolicy Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Default;
        if (json.Length > 16_384) throw new FormatException("Limit the volume policy to 16,384 characters.");
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2 });
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new FormatException("Enter a volume policy JSON object.");

        var result = new VolumePolicy();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in doc.RootElement.EnumerateObject())
        {
            if (!seen.Add(field.Name)) throw new FormatException("Specify each field only once.");
            switch (field.Name)
            {
                case "include": result._include = Patterns(field.Value); break;
                case "exclude": result._exclude = Patterns(field.Value); break;
                case "defaultLevel":
                    result.DefaultLevel = ActivitySettings.ParseLevel(field.Value.GetString());
                    break;
                case "maxDepth": result.MaxDepth = Number(field, 0, 1024); break;
                case "minDurationMs": result.MinDurationMs = Number(field, 0, OneDayMs); break;
                case "successPercent": result.SuccessPercent = Number(field, 0, 100); break;
                case "slowest": result.Slowest = Number(field, 0, 4096); break;
                case "slowRunMs": result.SlowRunMs = Number(field, 0, OneDayMs); break;
                case "bufferEvents": result.BufferEvents = Number(field, 1, 65_536); break;
                case "bufferBytes": result.BufferBytes = Number(field, 1, 67_108_864); break;
                case "perJob": result.PerJob = Number(field, 1, 1_000_000); break;
                case "perMinute": result.PerMinute = Number(field, 1, 1_000_000); break;
                case "flushIntervalMs": result.FlushIntervalMs = Number(field, 1, OneDayMs); break;
                case "fallbackPercent": result.FallbackPercent = Number(field, 0, 100); break;
                default: throw new FormatException("Unknown field. Check the spelling and case of each name.");
            }
        }
        return result;
    }

    private static int Number(JsonProperty field, int min, int max)
    {
        if (field.Value.ValueKind != JsonValueKind.Number || !field.Value.TryGetInt32(out int value) ||
            value < min || value > max)
            throw new FormatException($"Choose an integer from {min} through {max} for {field.Name}.");
        return value;
    }

    private static string[] Patterns(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() > 64)
            throw new FormatException("Enter an array of up to 64 type patterns.");
        var patterns = new string[element.GetArrayLength()];
        int index = 0;
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } text ||
                string.IsNullOrWhiteSpace(text) || text.Length > 512)
                throw new FormatException("Use nonempty type patterns of up to 512 characters.");
            patterns[index++] = text;
        }
        return patterns;
    }
}
