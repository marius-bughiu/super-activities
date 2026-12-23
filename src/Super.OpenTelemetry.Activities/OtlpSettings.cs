using System.Globalization;
using Super.Extensions;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;

namespace Super.OpenTelemetry.Activities;

#pragma warning disable SUPEREXP001
/// <summary>
/// Exporter settings of one run. The standard OTEL_* variables rank just below the matching SUPER_
/// variable and above every other source. A variable for traces ranks above the one for all signals.
/// </summary>
internal sealed class OtlpSettings
{
    // Operators decide this in the Robot's environment or machine file, so it is not a project setting.
    private const string PlainHttp = "Super.OpenTelemetry.AllowPlainHttp";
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
        if (run.IsDisabled(typeof(OpenTelemetryExtension)) || Is(run, "OTEL_SDK_DISABLED", "true") ||
            run.EnvironmentValue("OTEL_TRACES_EXPORTER") is { } exporters &&
                !exporters.Split(',', StringSplitOptions.TrimEntries).Contains("otlp", StringComparer.OrdinalIgnoreCase) ||
            !Flag(run, Keys.Enabled, true, warn)) return null;
        // An unsupported protocol needs no address, so a missing asset cannot fail the job.
        if (!Protocol(run, warn) || Address(run, warn) is not { } endpoint) return null;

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
            Endpoint = endpoint,
            Headers = ReadHeaders(run, warn),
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

    /// <summary>The name of the standard variable that applies to traces, or null if neither is set.</summary>
    private static string? Variable(RunConfiguration run, string name) =>
        new[] { "OTEL_EXPORTER_OTLP_TRACES_" + name, "OTEL_EXPORTER_OTLP_" + name }
            .FirstOrDefault(variable => run.EnvironmentValue(variable) != null);

    // The specification keeps an address for traces as it is and extends a base address by the signal's path.
    private static Uri? Address(RunConfiguration run, Action<string> warn)
    {
        var standard = Variable(run, "ENDPOINT");
        var text = run.Resolve(Keys.Endpoint, environmentVariable: standard)?.GetValue().Trim();
        if (string.IsNullOrEmpty(text))
        {
            warn("OpenTelemetry is dormant. Set OTEL_EXPORTER_OTLP_ENDPOINT or the Endpoint project setting.");
            return null;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https") ||
            address.UserInfo.Length > 0 || address.Fragment.Length > 0)
        {
            warn("OpenTelemetry is dormant. The collector address must start with http:// or https:// " +
                "and must not contain a user name or a fragment.");
            return null;
        }
        // The transport never sends a loopback request through a proxy, so it stays on this computer.
        if (address is { Scheme: "http", IsLoopback: false } &&
            !(bool.TryParse(run.ResolveOperator(PlainHttp), out bool allowed) && allowed))
        {
            warn("OpenTelemetry is dormant. The collector address sends traces and headers to another host " +
                $"without encryption. Use https or set {RunConfiguration.Variable(PlainHttp)}=true on the Robot.");
            return null;
        }
        if (standard == "OTEL_EXPORTER_OTLP_TRACES_ENDPOINT" &&
            run.EnvironmentValue(RunConfiguration.Variable(Keys.Endpoint)) == null) return address;
        var path = address.AbsolutePath;
        return new UriBuilder(address) { Path = path + (path.EndsWith('/') ? "" : "/") + "v1/traces" }.Uri;
    }

    private static bool Protocol(RunConfiguration run, Action<string> warn)
    {
        if (Variable(run, "PROTOCOL") is not { } variable || Is(run, variable, "http/protobuf")) return true;
        if (Is(run, variable, "grpc"))
        {
            warn($"OpenTelemetry is dormant. gRPC is not supported. Set {variable}=http/protobuf and " +
                "use the collector's HTTP address, usually on port 4318.");
            return false;
        }
        warn($"OpenTelemetry supports only http/protobuf and ignores {variable}.");
        return true;
    }

    private static List<KeyValuePair<string, string>> ReadHeaders(RunConfiguration run, Action<string> warn)
    {
        var result = new List<KeyValuePair<string, string>>();
        var text = run.Resolve(Keys.Headers, secret: true, Variable(run, "HEADERS"))?.GetValue();
        if (string.IsNullOrWhiteSpace(text)) return result;
        using var probe = new HttpRequestMessage();
        var entries = text.Split(',');
        for (int i = 0; i < entries.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(entries[i])) continue;
            // Encoded credentials can end in equals signs. Only the first one separates the name.
            var pair = entries[i].Split('=', 2);
            var name = Uri.UnescapeDataString(pair[0].Trim());
            var value = Uri.UnescapeDataString(pair[^1].Trim());
            // Text of the job can repeat the decoded value, or the part after a scheme such as Bearer.
            run.Protect(value);
            run.Protect(value[(value.IndexOf(' ') + 1)..]);
            // HttpClient refuses these on every request, with the value in its error.
            if (pair.Length < 2 || value.Any(static c => c is < ' ' or > '~') || !probe.Headers.TryAddWithoutValidation(name, value))
                warn($"OpenTelemetry ignored header {i + 1}. Use name=value pairs and percent-encode commas.");
            else result.Add(new(name, value));
        }
        return result;
    }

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
