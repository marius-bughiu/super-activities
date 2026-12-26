using System.Text;
using System.Text.RegularExpressions;
using Super.Extensions;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;

namespace Super.OpenTelemetry.Activities;

#pragma warning disable SUPEREXP001
/// <summary>
/// Where and how a run sends one signal. For the address and the headers a SUPER_ variable ranks above the standard
/// variables, these above the project settings, and the preset comes last. The temporality is only the preset's default:
/// what the backend expects for metrics, or null if it documents no preference. The settings of a metric exporter must
/// rank OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE above it.
/// </summary>
internal sealed record OtlpTarget(Uri Address, IReadOnlyList<KeyValuePair<string, string>> Headers, string? Temporality)
{
    // Operators decide this in the Robot's environment or machine file, so it is not a project setting.
    private const string PlainHttp = "Super.OpenTelemetry.AllowPlainHttp";

    /// <summary>
    /// Every exporter of a signal asks this first. Null means that the run must not send the signal, and one message
    /// says why.
    /// </summary>
    /// <param name="run">The settings of the run.</param>
    /// <param name="signal">What the exporter sends.</param>
    /// <param name="warn">Receives the message.</param>
    /// <param name="refuse">Receives it instead if the preset's backend does not take this signal at all.</param>
    internal static OtlpTarget? Read(RunConfiguration run, OtlpSignal signal, Action<string> warn, Action<string>? refuse = null)
    {
        if (OtlpPreset.Read(run, warn) is not { } preset) return null;
        if (preset.For(signal) is not { } accepted)
        {
            var others = Enum.GetValues<OtlpSignal>().Where(other => preset.For(other) != null);
            (refuse ?? warn)($"OpenTelemetry sends no {Lower(signal)}. {preset.Name} accepts only {string.Join(" and ", others.Select(Lower))} over OTLP.");
            return null;
        }
        // An unsupported protocol needs no address, so a missing asset cannot fail the job.
        if (!Protocol(run, signal, warn) || ReadAddress(run, signal, preset, warn) is not { } address) return null;
        var headers = ReadHeaders(run, signal, warn);
        if (!AddKey(run, preset, headers, warn)) return null;
        foreach (var (name, value) in accepted.Headers ?? []) if (!Has(headers, name)) headers.Add(new(name, value));
        return new(address, headers, accepted.Temporality);
    }

    /// <summary>The name of the standard variable that applies to a signal, or null if neither is set.</summary>
    internal static string? Variable(RunConfiguration run, OtlpSignal signal, string name) =>
        new[] { Specific(signal, name), "OTEL_EXPORTER_OTLP_" + name }
            .FirstOrDefault(variable => run.EnvironmentValue(variable) != null);

    private static string Specific(OtlpSignal signal, string name) =>
        $"OTEL_EXPORTER_OTLP_{signal.ToString().ToUpperInvariant()}_{name}";

    private static string Lower(OtlpSignal signal) => signal.ToString().ToLowerInvariant();

    // The specification keeps an address for one signal as it is and extends a base address by the signal's path.
    private static Uri? ReadAddress(RunConfiguration run, OtlpSignal signal, OtlpPreset preset, Action<string> warn)
    {
        var standard = Variable(run, signal, "ENDPOINT");
        var text = run.Resolve(Keys.Endpoint, environmentVariable: standard)?.GetValue().Trim();
        if (string.IsNullOrEmpty(text)) (text, standard) = (preset.Endpoint, null);
        if (string.IsNullOrEmpty(text))
        {
            warn(preset == OtlpPreset.Generic
                ? "OpenTelemetry is dormant. Set OTEL_EXPORTER_OTLP_ENDPOINT or the Endpoint project setting."
                : $"OpenTelemetry is dormant. The preset {preset.Name} has no address. " +
                    (preset.Hint ?? "Set Endpoint to the OTLP address that the backend shows for your account."));
            return null;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https") ||
            address.UserInfo.Length > 0 || address.Fragment.Length > 0)
        {
            warn("OpenTelemetry is dormant. The collector address must start with http:// or https:// " +
                "and must not contain a user name or a fragment.");
            return null;
        }
        if (preset.RefusedHost != null && address.IdnHost.TrimEnd('.').EndsWith(preset.RefusedHost, StringComparison.OrdinalIgnoreCase))
        {
            warn($"OpenTelemetry is dormant. The preset {preset.Name} cannot use this address. {preset.Hint}");
            return null;
        }
        // The transport never sends a loopback request through a proxy, so it stays on this computer.
        if (address is { Scheme: "http", IsLoopback: false } &&
            !(bool.TryParse(run.ResolveOperator(PlainHttp), out bool allowed) && allowed))
        {
            warn("OpenTelemetry is dormant. The collector address sends telemetry and headers to another host " +
                $"without encryption. Use https or set {RunConfiguration.Variable(PlainHttp)}=true on the Robot.");
            return null;
        }
        if (run.EnvironmentValue(RunConfiguration.Variable(Keys.Endpoint)) != null) standard = null;
        if (standard == Specific(signal, "ENDPOINT")) return address;

        var path = address.AbsolutePath;
        var suffix = OtlpPreset.StandardPath(signal);
        // The specification fixes the path below a standard variable. Below Super's own setting the preset knows it.
        if (standard == null && preset != OtlpPreset.Generic)
        {
            suffix = preset.PathOf(signal);
            // Some backends show the complete address of one signal. Without its path it is the base address.
            var known = path.TrimEnd('/');
            var shown = Enum.GetValues<OtlpSignal>().Select(each => "/" + preset.PathOf(each))
                .FirstOrDefault(end => known.EndsWith(end, StringComparison.Ordinal));
            if (shown != null) path = known[..^shown.Length];
        }
        return new UriBuilder(address) { Path = path + (path.EndsWith('/') ? "" : "/") + suffix }.Uri;
    }

    private static bool Protocol(RunConfiguration run, OtlpSignal signal, Action<string> warn)
    {
        if (Variable(run, signal, "PROTOCOL") is not { } variable ||
            "http/protobuf".Equals(run.EnvironmentValue(variable), StringComparison.OrdinalIgnoreCase)) return true;
        if ("grpc".Equals(run.EnvironmentValue(variable), StringComparison.OrdinalIgnoreCase))
        {
            warn($"OpenTelemetry is dormant. gRPC is not supported. Set {variable}=http/protobuf and " +
                "use the collector's HTTP address, usually on port 4318.");
            return false;
        }
        warn($"OpenTelemetry supports only http/protobuf and ignores {variable}.");
        return true;
    }

    private static List<KeyValuePair<string, string>> ReadHeaders(RunConfiguration run, OtlpSignal signal, Action<string> warn)
    {
        var result = new List<KeyValuePair<string, string>>();
        var text = run.Resolve(Keys.Headers, secret: true, Variable(run, signal, "HEADERS"))?.GetValue();
        if (string.IsNullOrWhiteSpace(text)) return result;
        var entries = text.Split(',');
        for (int i = 0; i < entries.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(entries[i])) continue;
            // Encoded credentials can end in equals signs. Only the first one separates the name.
            var pair = entries[i].Split('=', 2);
            var name = Uri.UnescapeDataString(pair[0].Trim());
            // Spaces around a value mean nothing in HTTP, also if they are encoded here.
            var value = Uri.UnescapeDataString(pair[^1].Trim()).Trim(' ', '\t');
            // Text of the job can repeat the decoded value, or the part after a scheme such as Bearer.
            run.Protect(value);
            var credential = value[(value.IndexOf(' ') + 1)..];
            run.Protect(credential);
            if (value.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) ProtectPair(run, Decode(credential).Trim());
            // Sentry puts its key between other fields of the value.
            foreach (Match field in Regex.Matches(value, @"\bsentry_(?:key|secret)\s*=\s*([^\s,;""]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                run.Protect(field.Groups[1].Value);
            if (pair.Length < 2 || !Valid(name, value))
                warn($"OpenTelemetry ignored header {i + 1}. Use name=value pairs and percent-encode commas.");
            else result.Add(new(name, value));
        }
        return result;
    }

    // False if the backend would refuse every request.
    private static bool AddKey(RunConfiguration run, OtlpPreset preset, List<KeyValuePair<string, string>> headers, Action<string> warn)
    {
        // An explicit header wins. The key is then not read, so its asset can be missing.
        if (preset.Key is { } header && Has(headers, header.Header)) return true;
        var key = (preset.Key == null ? UnusedKey(run) : run.Resolve(Keys.ApiKey, secret: true)?.GetValue())?.Trim();
        // The run protects the stored text, which can end in a line end. Text of the job repeats the key without it.
        run.Protect(key ?? "");
        if (preset.Key == null)
        {
            if (!string.IsNullOrEmpty(key))
                warn($"OpenTelemetry ignored the API key. The preset {preset.Name} does not define a header for it. Use Headers asset.");
            return true;
        }
        if (string.IsNullOrEmpty(key))
        {
            warn($"OpenTelemetry is dormant. The preset {preset.Name} needs a key. " +
                $"Set {RunConfiguration.Variable(Keys.ApiKey)} or the API key asset project setting.");
            return false;
        }
        if (preset.Key.Pair)
        {
            // Backends show the pair also in its encoded form.
            var pair = key.Contains(':') ? key : Decode(key).Trim();
            int colon = pair.IndexOf(':');
            if (colon <= 0 || colon == pair.Length - 1)
            {
                warn($"OpenTelemetry is dormant. The key of the preset {preset.Name} must be the instance ID, a colon and the token.");
                return false;
            }
            ProtectPair(run, pair);
            key = Convert.ToBase64String(Encoding.UTF8.GetBytes(pair));
            run.Protect(key);
        }
        var value = preset.Key.Format.Replace("{key}", key);
        run.Protect(value);
        if (!Valid(preset.Key.Header, value))
        {
            warn($"OpenTelemetry is dormant. The key of the preset {preset.Name} contains characters that a header cannot hold.");
            return false;
        }
        headers.Add(new(preset.Key.Header, value));
        return true;
    }

    // Only a warning depends on it, so a missing asset must not stop every sink of the run.
    private static string? UnusedKey(RunConfiguration run)
    {
        // The setting is always a secret, also without saying so here.
        try { return run.ResolveOptional(Keys.ApiKey); }
        catch (ConfigurationFailure) { return null; }
    }

    // A name, a colon and a secret. The secret alone is a credential too.
    private static void ProtectPair(RunConfiguration run, string pair)
    {
        run.Protect(pair);
        run.Protect(pair[(pair.IndexOf(':') + 1)..]);
    }

    private static string Decode(string base64)
    {
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(base64)); }
        catch (FormatException) { return ""; }
    }

    private static bool Has(List<KeyValuePair<string, string>> headers, string name) =>
        headers.Exists(header => header.Key.Equals(name, StringComparison.OrdinalIgnoreCase));

    // HttpClient refuses these on every request, with the value in its error.
    private static bool Valid(string name, string value)
    {
        using var probe = new HttpRequestMessage();
        return value.All(static c => c is >= ' ' and <= '~') && probe.Headers.TryAddWithoutValidation(name, value);
    }
}
#pragma warning restore SUPEREXP001
