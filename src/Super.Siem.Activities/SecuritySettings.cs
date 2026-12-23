using System.Globalization;
using Super.Extensions;
using UiPath.Activities.Api.Base;

namespace Super.Siem.Activities;

// Anything that authorizes output belongs to the machine's operator. A project can only
// choose how its own steps are classified and which business properties it may add.
internal sealed class SecuritySettings
{
    internal const string Prefix = "Super.Siem.";
    internal static readonly SecuritySettings Off = new();

    internal bool Enabled { get; init; }
    /// <summary>One factory per destination. Each run opens its own pipelines.</summary>
    internal IReadOnlyList<Func<SinkPipeline>> Destinations { get; init; } = [];
    internal bool RegisteredSinks { get; init; }
    internal bool CaptureInputs { get; init; }
    internal SecurityActivityMap Map { get; init; } = SecurityActivityMap.Default;
    internal IReadOnlySet<string> Properties { get; init; } = new HashSet<string>();

    internal static SecuritySettings Read(IActivitiesSettingsReader? reader)
    {
        try
        {
            var settings = reader as RunConfiguration ?? new RunConfiguration(reader);
            if (settings.Disabled || settings.Failed) return Off;
            string? Operator(string name) => settings.ResolveOperator(Prefix + name);
            // A mistake in the project must not turn off what the operator enabled.
            T Project<T>(string key, Func<string?, T> parse, string fallback)
            {
                string? text = settings.Resolve(key)?.GetValue();
                try { return parse(text); }
                catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
                {
                    RunHealth.Warn("SUPER-D014", $"{key} is invalid. This run uses {fallback}.");
                    return parse(null);
                }
            }

            if (!Flag(Operator("Enabled"))) return Off;
            var destinations = new List<Func<SinkPipeline>>();
            if (Operator("File.Directory") is { } directory)
                destinations.Add(SecurityFileSink.Create(directory, Limit(Operator("File.MaxFiles"), 1000, 10000),
                    Limit(Operator("File.RetentionDays"), 7, 3650)));
            bool sinks = Flag(Operator("RegisteredSinks"));
            if (destinations.Count == 0 && !sinks) throw new FormatException();

            return new()
            {
                Enabled = true,
                Destinations = destinations,
                RegisteredSinks = sinks,
                CaptureInputs = Flag(Operator("CaptureInputs")),
                Map = Project(SiemSettingKeys.ActivityMap, SecurityActivityMap.Parse, "the default activity map"),
                Properties = Project(SiemSettingKeys.Properties, Names, "no business properties")
            };
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Never disclose the directory or the rejected text.
            RunHealth.Warn("SUPER-D014", "Security events are off for this run. Check the Super.Siem settings and destination.");
            return Off;
        }
    }

    private static HashSet<string> Names(string? list)
    {
        var names = (list ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);
        return names.Count <= 16 && names.All(SecurityRecord.ValidName) ? names
            : throw new FormatException("List up to 16 names. Start each one with a letter and use letters, digits, underscores and hyphens.");
    }

    internal static string ValidateProperties(string? list)
    {
        if (list != null && RedactionSettings.IsAsset(list)) return string.Empty;
        try { Names(list); return string.Empty; }
        catch (FormatException ex) { return ex.Message; }
    }

    private static bool Flag(string? text) => text != null && (bool.TryParse(text, out bool on) ? on : throw new FormatException());

    private static int Limit(string? text, int fallback, int maximum) =>
        text == null ? fallback : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) &&
            value >= 1 && value <= maximum ? value : throw new FormatException();
}
