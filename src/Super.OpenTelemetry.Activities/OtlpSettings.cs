using System.Globalization;
using Super.Extensions;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;

namespace Super.OpenTelemetry.Activities;

#pragma warning disable SUPEREXP001
/// <summary>
/// Exporter settings of one run. The standard OTEL_* variables rank just below the matching SUPER_
/// variable and above every other source. A variable for traces ranks above the one for all signals.
/// A preset ranks last.
/// </summary>
internal sealed class OtlpSettings
{
    internal const int DefaultTimeoutMs = 10_000;
    internal const int DefaultFlushTimeoutSeconds = 5;

    internal Uri Endpoint { get; private init; } = null!;
    internal IReadOnlyList<KeyValuePair<string, string>> Headers { get; private init; } = [];
    internal bool Compress { get; private init; }
    internal TimeSpan Timeout { get; private init; }
    internal TimeSpan FlushTimeout { get; private init; }
    internal bool Arguments { get; private init; }
    internal bool Messages { get; private init; }
    internal bool ExceptionEvents { get; private init; }
    internal OtlpResource Resource { get; private init; } = null!;

    /// <summary>
    /// Returns null if this run sends no traces. Each reason other than an explicit switch gives one warning.
    /// A failed asset lookup throws and leaves the decision to the run's attach policy.
    /// </summary>
    internal static OtlpSettings? Read(RunConfiguration run, Action<string> warn)
    {
        // The standard switches of OpenTelemetry cannot turn off what the operator's policy turns on.
        bool switchedOff = !run.Enforces(Keys.Enabled) && (Is(run, "OTEL_SDK_DISABLED", "true") ||
            run.EnvironmentValue("OTEL_TRACES_EXPORTER") is { } exporters &&
                !exporters.Split(',', StringSplitOptions.TrimEntries).Contains("otlp", StringComparer.OrdinalIgnoreCase));
        if (run.IsDisabled(typeof(OpenTelemetryExtension)) || switchedOff ||
            !Flag(run, Keys.Enabled, true, warn)) return null;
        if (OtlpTarget.Read(run, OtlpSignal.Traces, warn) is not { } target) return null;

        foreach (var name in new[] { "CERTIFICATE", "CLIENT_CERTIFICATE", "CLIENT_KEY" })
            if (Variable(run, name) is { } variable)
                warn($"OpenTelemetry does not read {variable}. Configure certificates in Outbound HTTP.");

        var signal = run.EnvironmentValue("OTEL_SEMCONV_EXCEPTION_SIGNAL_OPT_IN")?.ToLowerInvariant()
            .Split(',', StringSplitOptions.TrimEntries) ?? [];
        bool events = signal.Contains("logs/dup") || !signal.Contains("logs");
        if (!events)
            warn("OTEL_SEMCONV_EXCEPTION_SIGNAL_OPT_IN=logs removes exception events from spans. " +
                "Super does not export exception log records yet.");

        var compression = run.Resolve(Keys.Compression, environmentVariable: Variable(run, "COMPRESSION"))?.GetValue().Trim();
        bool plain = "none".Equals(compression, StringComparison.OrdinalIgnoreCase);
        if (!plain && !string.IsNullOrEmpty(compression) && !compression.Equals("gzip", StringComparison.OrdinalIgnoreCase))
            warn("OpenTelemetry supports gzip or none for compression. It uses gzip.");

        int timeout = Number(run, Keys.TimeoutMs, DefaultTimeoutMs, 0, int.MaxValue, warn, Variable(run, "TIMEOUT"));
        return new()
        {
            Endpoint = target.Address,
            Headers = target.Headers,
            Compress = !plain,
            Timeout = timeout == 0 ? TimeSpan.FromHours(1) : TimeSpan.FromMilliseconds(timeout),
            FlushTimeout = TimeSpan.FromSeconds(Number(run, Keys.FlushTimeoutSeconds, DefaultFlushTimeoutSeconds, 1, 30, warn)),
            Arguments = Flag(run, Keys.CaptureArguments, false, warn),
            Messages = Flag(run, Keys.CaptureExceptionMessages, false, warn),
            ExceptionEvents = events,
            Resource = OtlpResource.Read(run, warn),
        };
    }

    private static bool Is(RunConfiguration run, string variable, string value) =>
        value.Equals(run.EnvironmentValue(variable), StringComparison.OrdinalIgnoreCase);

    private static string? Variable(RunConfiguration run, string name) => OtlpTarget.Variable(run, OtlpSignal.Traces, name);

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
