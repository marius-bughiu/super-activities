using System.Globalization;
using Super.Extensions;
using UiPath.Activities.Api.Base;

namespace Super.Siem.Activities;

/// <summary>A place for finished records that the machine's operator turned on.</summary>
/// <param name="Open">Opens the pipeline of one run. Null if this machine cannot use the destination.</param>
/// <param name="AllEvents">Whether it also takes actions and business events.</param>
/// <param name="Traced">Whether ETW gets the same records.</param>
/// <param name="Confirms">False if an accepted record can be lost without an error.</param>
/// <param name="Route">The address behind an HTTP destination, for Check Super Connections.</param>
internal sealed record SecurityDestination(Func<SinkPipeline>? Open, bool AllEvents = true, bool Traced = false, bool Confirms = true,
    SecurityRoute? Route = null)
{
    // The start and the end of a run, a problem with the policy and a delivery test go everywhere.
    internal bool Takes(string kind) => AllEvents || kind == "test" || kind.StartsWith("policy.", StringComparison.Ordinal) ||
        kind.StartsWith("run.", StringComparison.Ordinal);
}

/// <param name="Name">The public name of the destination's pipeline.</param>
/// <param name="Transport">The transport that delivers the records.</param>
/// <param name="Endpoint">The address that receives them.</param>
internal sealed record SecurityRoute(string Name, OutboundHttp Transport, Uri Endpoint);

// Anything that authorizes output belongs to the machine's operator. A project can only
// choose how its own steps are classified and which business properties it may add.
internal sealed class SecuritySettings
{
    internal const string Prefix = "Super.Siem.";
    internal static readonly SecuritySettings Off = new();

    internal bool Enabled { get; init; }
    internal IReadOnlyList<SecurityDestination> Destinations { get; init; } = [];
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
            if (!Flag(Operator("Enabled"))) return Off;
            // The end of a run waits once for all destinations, so they need the same limit.
            var flush = TimeSpan.FromSeconds(Limit(Operator("FlushTimeoutSeconds"), 5, 60));
            var destinations = new List<SecurityDestination>();
            if (Operator("File.Directory") is { } directory)
                destinations.Add(new(SecurityFileSink.Create(directory, Limit(Operator("File.MaxFiles"), 1000, 10000),
                    Limit(Operator("File.RetentionDays"), 7, 3650), flush)));
            // A machine without one of these keeps its other destinations.
            void Add(string name, Func<TimeSpan, Func<SinkPipeline>?> create, string problem, bool log = false)
            {
                if (!Flag(Operator(name + ".Enabled"))) return;
                bool all = Flag(Operator(name + ".AllEvents"));
                var open = create(flush);
                if (open == null) RunHealth.Warn("SUPER-D014", problem);
                bool confirms = !log || !SecurityEventLogSink.DropsEventsWhenFull();
                if (!confirms) RunHealth.Warn("SUPER-D014", "The Windows event log SuperActivities keeps its old events. " +
                    "When it is full, Windows drops new ones without an error. Run Register-SuperEventLog.ps1 to change that.");
                destinations.Add(new(open, all, Traced: log, confirms));
            }
            Add("EventLog", SecurityEventLogSink.Create, OperatingSystem.IsWindows()
                ? "The Windows event log SuperActivities is not registered on this machine and gets no security events. " +
                    "Other destinations are not affected. See Register-SuperEventLog.ps1."
                : "Only Windows has an event log for security events. Other destinations, such as " +
                    "Super.Siem.StandardOutput.Enabled, are not affected.", log: true);
            Add("StandardOutput", SecurityOutputSink.Create, "Security events cannot go to standard output on Windows.");
            if (SplunkSettings.Open(settings, flush) is { } splunk) destinations.Add(splunk);
            if (SentinelSettings.Open(settings, flush) is { } sentinel) destinations.Add(sentinel);
            if (SyslogSettings.Open(settings, flush) is { } syslog) destinations.Add(syslog);
            bool sinks = Flag(Operator("RegisteredSinks"));
            if (destinations.Count == 0 && !sinks) throw new FormatException();

            return new()
            {
                Enabled = true,
                Destinations = destinations,
                RegisteredSinks = sinks,
                CaptureInputs = Flag(Operator("CaptureInputs")),
                Map = Project(settings, SiemSettingKeys.ActivityMap, SecurityActivityMap.Parse, "the default activity map"),
                Properties = BusinessProperties(settings)
            };
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Never disclose the directory or the rejected text.
            RunHealth.Warn("SUPER-D014", "Security events are off for this run. Check the Super.Siem settings and destination.");
            return Off;
        }
    }

    // A mistake in the project must not turn off what the operator enabled.
    private static T Project<T>(RunConfiguration settings, string key, Func<string?, T> parse, string fallback)
    {
        try { return parse(settings.ResolveOptional(key)); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D014", $"{key} is invalid or unavailable. This run uses {fallback}.");
            return parse(null);
        }
    }

    /// <summary>The business properties that may be recorded. The audit trail needs them while the forwarder is off.</summary>
    internal static IReadOnlySet<string> BusinessProperties(RunConfiguration? settings) =>
        Project(settings ?? new RunConfiguration(), SiemSettingKeys.Properties, Names, "no business properties");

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
