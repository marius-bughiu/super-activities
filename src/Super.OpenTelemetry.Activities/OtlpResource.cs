using System.Text;
using System.Text.RegularExpressions;
using Super.Extensions;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.OpenTelemetry.Activities;

#pragma warning disable SUPEREXP001
/// <summary>What produced the telemetry. Configured attributes add to or replace those of the run.</summary>
internal sealed class OtlpResource
{
    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);
    private readonly Dictionary<string, string> _configured = new(StringComparer.Ordinal);

    internal static OtlpResource Read(RunConfiguration run, Action<string> warn)
    {
        var result = new OtlpResource();
        var service = run.Resolve(Keys.ServiceName,
            environmentVariable: run.EnvironmentValue("OTEL_SERVICE_NAME") == null ? null : "OTEL_SERVICE_NAME");
        var attributes = run.Resolve(Keys.ResourceAttributes);
        // The later entry wins. Values from the job's environment follow those of the project.
        foreach (bool environment in new[] { false, true })
        {
            if (environment) result.Merge(run.EnvironmentValue("OTEL_RESOURCE_ATTRIBUTES"), "OTEL_RESOURCE_ATTRIBUTES", warn);
            if (attributes != null && environment == (attributes.Source == ConfigurationSource.Environment))
                result.Merge(attributes.GetValue(), Keys.ResourceAttributes, warn);
            if (service != null && environment == (service.Source == ConfigurationSource.Environment) &&
                !string.IsNullOrWhiteSpace(service.GetValue()))
                result._configured[Names.ServiceName] = service.GetValue().Trim();
        }
        return result;
    }

    // One malformed pair makes the whole list doubtful. The specification asks to discard all of it.
    private void Merge(string? text, string source, Action<string> warn)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            var pairs = text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(static entry =>
            {
                var pair = entry.Split('=', 2);
                var key = Decode(pair[0].Trim());
                return pair.Length == 2 && key.Length > 0 ? (key, Decode(pair[1].Trim())) : throw new FormatException();
            }).ToArray();
            foreach (var (key, value) in pairs)
            {
                // Dashboards rely on the names that Super defines.
                if (!key.StartsWith(TelemetrySchema.Prefix, StringComparison.Ordinal)) _configured[key] = value;
            }
        }
        catch (Exception ex) when (ex is FormatException or DecoderFallbackException)
        {
            warn($"OpenTelemetry ignored {source}. Use key=value pairs and percent-encode commas and equals signs in them.");
        }
    }

    private static string Decode(string text)
    {
        if (Regex.IsMatch(text, "%(?![0-9A-Fa-f]{2})")) throw new FormatException();
        return Regex.Replace(text, "(%[0-9A-Fa-f]{2})+",
            static run => Strict.GetString(Convert.FromHexString(run.Value.Replace("%", ""))));
    }

    /// <summary>The run's identity, already filtered by its redaction policy, below the configured attributes.</summary>
    /// <param name="run">The run with everything that is known now.</param>
    /// <param name="origin">The run as the first span of the trace described it. Backends would show a second service if
    /// a later span supplied the missing name or another instance ID.</param>
    internal IReadOnlyCollection<KeyValuePair<string, string>> For(RunContext run, RunContext? origin = null)
    {
        origin ??= run;
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) result[key] = value;
        }
        // The specification defines this name for a service without one.
        Add(Names.ServiceName, "unknown_service:" + Path.GetFileNameWithoutExtension(Environment.ProcessPath));
        if (origin.ProcessName != null) Add(Names.ServiceName, run.ProcessName);
        Add(Names.ServiceVersion, run.ProcessVersion);
        Add(Names.ServiceInstanceId, (origin.JobId ?? origin.ProvenanceId).ToString("D"));
        Add(Names.HostName, run.MachineName);
        Add(Names.JobKey, run.JobId?.ToString("D"));
        Add(Names.ProcessKey, run.ProcessKey);
        Add(Names.FolderName, run.FolderName);
        Add(Names.RobotName, run.RobotName);
        Add(Names.TenantName, run.TenantName);
        Add(Names.OrganizationId, run.OrganizationId);
        foreach (var (key, value) in _configured) result[key] = value;
        return result;
    }

    /// <summary>
    /// The resource of the job without what is different for each job. Every other value of <c>service.instance.id</c>
    /// is one more set of series in Prometheus, so it names the slot and not the job. See docs/metrics-identity.md.
    /// </summary>
    internal IReadOnlyCollection<KeyValuePair<string, string>> ForMetrics(RunContext run, MetricSlot slot)
    {
        var result = new Dictionary<string, string>(For(run), StringComparer.Ordinal);
        result.Remove(Names.JobKey);
        // Two jobs with the same configured ID would still mix their numbers.
        result[Names.ServiceInstanceId] = _configured.TryGetValue(Names.ServiceInstanceId, out var given)
            ? $"{given}-{slot.Suffix}" : $"{run.MachineName ?? "host"}-{slot.Id[..8]}";
        return result;
    }
}
#pragma warning restore SUPEREXP001
