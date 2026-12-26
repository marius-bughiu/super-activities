using Super.Extensions;
using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;

namespace Super.OpenTelemetry.Activities;

/// <summary>Discovered by UiPath Studio, which calls <see cref="Initialize"/>. Adds an "OpenTelemetry" category to Project Settings.</summary>
public sealed class OpenTelemetryDesignRegistration : IRegisterWorkflowDesignApi
{
    /// <summary>Registers the OpenTelemetry project settings in Studio.</summary>
    public void Initialize(IWorkflowDesignApi api) => Register(api.Settings);

    internal static void Register(IActivitiesSettingsService settings)
    {
        var category = new SettingsCategory
        {
            Key = Keys.Category,
            Header = "OpenTelemetry",
            Description = "Traces, metrics and logs for an OTLP/HTTP collector.",
        };
        settings.AddCategory(category);

        void Add<T>(string key, string label, string description, T value, Func<T, string>? validate = null)
        {
            var setting = new SingleValueEditorDescription<T>
            {
                Key = key,
                Label = label,
                Description = description,
                DefaultValue = value,
            };
            if (validate != null) setting.Validate = validate;
            settings.AddSetting(category, setting);
        }

        static string AssetOnly(string value) => string.IsNullOrWhiteSpace(value) || RedactionSettings.IsAsset(value)
            ? string.Empty : "Enter only asset:Name.";

        Add(Keys.Enabled, "Enabled", "Whether traces, metrics and logs are sent.", true);
        settings.AddSetting(category, new SingleValueSelectorDescription
        {
            Key = Keys.Preset,
            Label = "Preset",
            Description = "Backend that receives the data. It supplies the paths, the header for the API key and the accepted signals. " +
                "Most backends also need Endpoint and API key asset. Variables and the other settings here win over the preset.",
            DefaultValue = OtlpPreset.Generic.Name,
            Values = OtlpPreset.All.Select(static preset => preset.Name).ToArray(),
        });
        Add(Keys.Endpoint, "Endpoint",
            "Base address of the collector, such as https://collector.example.org:4318, or asset:Name. Traces go to v1/traces, metrics to v1/metrics and logs to v1/logs below it unless the preset has other paths. OTEL_EXPORTER_OTLP_ENDPOINT overrides this value.",
            string.Empty);
        Add(Keys.Headers, "Headers asset",
            "Enter only asset:Name. The credential asset holds name=value pairs separated by commas, usually with an API key. OTEL_EXPORTER_OTLP_HEADERS overrides this value.",
            string.Empty, AssetOnly);
        Add(Keys.ApiKey, "API key asset",
            "Enter only asset:Name. The credential asset holds the key or token alone. The preset adds the header's name and format. SUPER_OPENTELEMETRY_API_KEY overrides this value.",
            string.Empty, AssetOnly);
        Add(Keys.Compression, "Compression", "Request compression, gzip or none.", "gzip",
            value => value?.Trim().ToLowerInvariant() is null or "" or "gzip" or "none" ? string.Empty : "Enter gzip or none.");
        Add(Keys.TimeoutMs, "Request timeout (ms)",
            "Time limit for one request with its retries. Zero allows up to one hour.", OtlpSettings.DefaultTimeoutMs,
            value => value >= 0 ? string.Empty : "Enter zero or more milliseconds.");
        Add(Keys.ServiceName, "Service name", "Name of the service in the backend. Blank uses the process name.", string.Empty);
        Add(Keys.ResourceAttributes, "Resource attributes",
            "More key=value pairs separated by commas, such as deployment.environment.name=test. Percent-encode commas and equals signs in values.",
            string.Empty);
        Add(Keys.CaptureArguments, "Capture arguments",
            "Add filtered arguments to activity spans. Other extensions can also see these values. Free text can contain sensitive data.", false);
        Add(Keys.CaptureExceptionMessages, "Capture exception messages",
            "Add filtered exception messages to failed spans. Messages can contain sensitive data.", false);
        Add(Keys.FlushTimeoutSeconds, "Flush timeout (seconds)",
            "How long the workflow waits for unsent spans, metrics and log messages at completion. Later ones may be lost when the process exits.",
            OtlpSettings.DefaultFlushTimeoutSeconds, value => value is >= 1 and <= 30 ? string.Empty : "Enter 1 to 30 seconds.");
        Add(Keys.Metrics, "Send metrics",
            "Send durations, faults, retries and queue transactions as metrics, and the values of Record Metric and Increment Counter. A preset whose backend takes no metrics turns them off.", true);
        Add(Keys.MetricTemporality, "Metric temporality",
            "cumulative or delta. Blank follows the preset, or cumulative without one. OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE overrides this value.",
            string.Empty, value => value?.Trim().ToLowerInvariant() is null or "" or "cumulative" or "delta" ? string.Empty : "Enter cumulative or delta.");
        Add(Keys.MetricSeriesLimit, "Metric series limit",
            "Largest number of series that one run sends for one metric. Further ones are combined in one series with otel.metric.overflow.",
            OtlpSettings.DefaultSeriesLimit, value => value is >= OtlpSettings.MinSeriesLimit and <= OtlpSettings.MaxSeriesLimit
                ? string.Empty : $"Enter {OtlpSettings.MinSeriesLimit} to {OtlpSettings.MaxSeriesLimit}.");
        Add(Keys.MetricQueues, "Queue names in metrics",
            "Queue names that metrics may contain, separated by commas. Others appear as _OTHER. Blank allows all names.", string.Empty);
        Add(Keys.Logs, "Send log messages",
            "Send the messages of Log Message activities with the trace and span they belong to. They pass the redaction rules, but free text can contain personal data.", false);
        settings.AddSetting(category, new SingleValueSelectorDescription
        {
            Key = Keys.MinimumLogLevel,
            Label = "Minimum log level",
            Description = "Lowest level of the log messages that are sent. The logging level of the Robot does not change it.",
            DefaultValue = OtlpSettings.DefaultMinimumSeverity.ToString(),
            Values = OtlpSettings.LogLevels.Select(static level => level.ToString()).ToArray(),
        });
    }
}
