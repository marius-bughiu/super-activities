using System.Globalization;
using Super.Extensions;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;

namespace Super.OpenTelemetry.Activities;

#pragma warning disable SUPEREXP001
/// <summary>
/// Exporter settings of one signal of one run. The standard OTEL_* variables rank just below the matching SUPER_
/// variable and above every other source. A variable for one signal ranks above the one for all signals.
/// A preset ranks last.
/// </summary>
internal sealed class OtlpSettings
{
    internal const int DefaultTimeoutMs = 10_000;
    internal const int DefaultFlushTimeoutSeconds = 5;
    internal const int DefaultSeriesLimit = 200, MinSeriesLimit = 10, MaxSeriesLimit = 2000;
    internal const LogSeverity DefaultMinimumSeverity = LogSeverity.Info;
    /// <summary>The levels of Log Message, from the lowest.</summary>
    internal static readonly LogSeverity[] LogLevels = Enum.GetValues<LogSeverity>()[1..];
    // The default of the OpenTelemetry SDKs.
    private const int DefaultExportIntervalMs = 60_000;

    internal Uri Endpoint { get; private init; } = null!;
    internal IReadOnlyList<KeyValuePair<string, string>> Headers { get; private init; } = [];
    internal bool Compress { get; private init; }
    internal TimeSpan Timeout { get; private init; }
    internal TimeSpan FlushTimeout { get; private init; }
    internal bool Arguments { get; private init; }
    internal bool Messages { get; private init; }
    internal bool ExceptionEvents { get; private init; }
    internal OtlpResource Resource { get; private init; } = null!;

    // For metrics only.
    internal bool Cumulative { get; private init; }
    internal int SeriesLimit { get; private init; }
    internal TimeSpan ExportInterval { get; private init; }
    /// <summary>The queues whose names may leave. Null allows all.</summary>
    internal IReadOnlySet<string>? Queues { get; private init; }

    /// <summary>For logs only. Messages below it are not read.</summary>
    internal LogSeverity MinimumSeverity { get; private init; }

    /// <summary>
    /// Returns null if this run does not send the signal. Each reason other than an explicit switch gives one warning.
    /// A failed asset lookup throws and leaves the decision to the run's attach policy.
    /// </summary>
    /// <param name="run">The settings of the run.</param>
    /// <param name="signal">Traces, metrics or logs.</param>
    /// <param name="warn">Receives the warnings.</param>
    /// <param name="refuse">Receives the reason instead if the backend of the preset does not take this signal.</param>
    internal static OtlpSettings? Read(RunConfiguration run, OtlpSignal signal, Action<string> warn, Action<string>? refuse = null)
    {
        // The standard switches of OpenTelemetry cannot turn off what the operator's policy turns on.
        bool switchedOff = !run.Enforces(Keys.Enabled) && (Is(run, "OTEL_SDK_DISABLED", "true") ||
            run.EnvironmentValue($"OTEL_{signal.ToString().ToUpperInvariant()}_EXPORTER") is { } exporters &&
                !exporters.Split(',', StringSplitOptions.TrimEntries).Contains("otlp", StringComparer.OrdinalIgnoreCase));
        if (run.IsDisabled(typeof(OpenTelemetryExtension)) || switchedOff ||
            !Flag(run, Keys.Enabled, true, warn) || signal == OtlpSignal.Metrics && !Flag(run, Keys.Metrics, true, warn) ||
            signal == OtlpSignal.Logs && !Flag(run, Keys.Logs, false, warn)) return null;
        var severity = signal == OtlpSignal.Logs ? Severity(run, warn) : LogSeverity.Unspecified;
        if (severity == null) return null;
        if (OtlpTarget.Read(run, signal, warn, refuse) is not { } target) return null;

        foreach (var name in new[] { "CERTIFICATE", "CLIENT_CERTIFICATE", "CLIENT_KEY" })
            if (OtlpTarget.Variable(run, signal, name) is { } variable)
                warn($"OpenTelemetry does not read {variable}. Configure certificates in Outbound HTTP.");

        var exceptions = run.EnvironmentValue("OTEL_SEMCONV_EXCEPTION_SIGNAL_OPT_IN")?.ToLowerInvariant()
            .Split(',', StringSplitOptions.TrimEntries) ?? [];
        bool events = exceptions.Contains("logs/dup") || !exceptions.Contains("logs");
        if (!events && signal == OtlpSignal.Traces)
            warn("OTEL_SEMCONV_EXCEPTION_SIGNAL_OPT_IN=logs removes exception events from spans. " +
                "Super does not export exception log records yet.");

        var compression = run.Resolve(Keys.Compression, environmentVariable: OtlpTarget.Variable(run, signal, "COMPRESSION"))?.GetValue().Trim();
        bool plain = "none".Equals(compression, StringComparison.OrdinalIgnoreCase);
        if (!plain && !string.IsNullOrEmpty(compression) && !compression.Equals("gzip", StringComparison.OrdinalIgnoreCase))
            warn("OpenTelemetry supports gzip or none for compression. It uses gzip.");

        int timeout = Number(run, Keys.TimeoutMs, DefaultTimeoutMs, 0, int.MaxValue, warn, OtlpTarget.Variable(run, signal, "TIMEOUT"));
        bool metrics = signal == OtlpSignal.Metrics, traces = signal == OtlpSignal.Traces;
        return new()
        {
            Endpoint = target.Address,
            Headers = target.Headers,
            Compress = !plain,
            Timeout = timeout == 0 ? TimeSpan.FromHours(1) : TimeSpan.FromMilliseconds(timeout),
            FlushTimeout = TimeSpan.FromSeconds(Number(run, Keys.FlushTimeoutSeconds, DefaultFlushTimeoutSeconds, 1, 30, warn)),
            // A signal does not read the settings of another one. A missing asset there would stop every extension of the run.
            Arguments = traces && Flag(run, Keys.CaptureArguments, false, warn),
            Messages = traces && Flag(run, Keys.CaptureExceptionMessages, false, warn),
            ExceptionEvents = events,
            Resource = OtlpResource.Read(run, warn),
            Cumulative = metrics && IsCumulative(run, target.Temporality, warn),
            SeriesLimit = metrics ? Number(run, Keys.MetricSeriesLimit, DefaultSeriesLimit, MinSeriesLimit, MaxSeriesLimit, warn) : 0,
            ExportInterval = TimeSpan.FromMilliseconds(metrics ? Interval(run, warn) : 0),
            Queues = metrics ? Names(run.Resolve(Keys.MetricQueues)?.GetValue()) : null,
            MinimumSeverity = severity.Value,
        };
    }

    // As for a switch, a typing error never sends more messages than intended.
    private static LogSeverity? Severity(RunConfiguration run, Action<string> warn)
    {
        var text = run.Resolve(Keys.MinimumLogLevel)?.GetValue().Trim();
        if (string.IsNullOrEmpty(text)) return DefaultMinimumSeverity;
        foreach (var level in LogLevels)
            if (level.ToString().Equals(text, StringComparison.OrdinalIgnoreCase)) return level;
        warn($"{Keys.MinimumLogLevel} must be {string.Join(", ", LogLevels)}. OpenTelemetry sends no log messages.");
        return null;
    }

    // The specification's default is cumulative. Only a backend that needs delta names it in its preset.
    private static bool IsCumulative(RunConfiguration run, string? preset, Action<string> warn)
    {
        const string variable = "OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE";
        bool expected = !"delta".Equals(preset, StringComparison.OrdinalIgnoreCase);
        var text = run.Resolve(Keys.MetricTemporality, environmentVariable: run.EnvironmentValue(variable) == null ? null : variable)?.GetValue().Trim();
        switch (text?.ToLowerInvariant())
        {
            case null or "": return expected;
            case "cumulative": return true;
            // Low memory means delta for every instrument that Super has.
            case "delta" or "lowmemory": return false;
        }
        warn($"{Keys.MetricTemporality} must be cumulative or delta. OpenTelemetry uses {(expected ? "cumulative" : "delta")}.");
        return expected;
    }

    private static int Interval(RunConfiguration run, Action<string> warn)
    {
        const string variable = "OTEL_METRIC_EXPORT_INTERVAL";
        var text = run.EnvironmentValue(variable);
        if (string.IsNullOrWhiteSpace(text)) return DefaultExportIntervalMs;
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value > 0) return value;
        warn($"{variable} must be a positive number of milliseconds. OpenTelemetry uses {DefaultExportIntervalMs}.");
        return DefaultExportIntervalMs;
    }

    // Orchestrator ignores the case of queue names.
    private static HashSet<string>? Names(string? list) => string.IsNullOrWhiteSpace(list) ? null
        : new(list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

    private static bool Is(RunConfiguration run, string variable, string value) =>
        value.Equals(run.EnvironmentValue(variable), StringComparison.OrdinalIgnoreCase);

    // An unreadable switch is off, so a typing error never sends more data.
    private static bool Flag(RunConfiguration run, string key, bool fallback, Action<string> warn)
    {
        var text = run.Resolve(key)?.GetValue();
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        if (bool.TryParse(text, out bool value)) return value;
        warn($"{key} must be true or false. It is off.");
        return false;
    }

    private static int Number(RunConfiguration run, string key, int fallback, int min, int max, Action<string> warn,
        string? variable = null)
    {
        var text = run.Resolve(key, environmentVariable: variable)?.GetValue();
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) &&
            value >= min && value <= max) return value;
        warn($"{key} is outside its range. OpenTelemetry uses {fallback}.");
        return fallback;
    }
}
#pragma warning restore SUPEREXP001
