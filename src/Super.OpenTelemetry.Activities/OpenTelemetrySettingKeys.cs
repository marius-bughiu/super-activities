namespace Super.OpenTelemetry.Activities;

/// <summary>Stable keys for the OpenTelemetry project settings. Studio and the resolver use the same keys.</summary>
public static class OpenTelemetrySettingKeys
{
    /// <summary>Studio category for OpenTelemetry.</summary>
    public const string Category = "Super.OpenTelemetry";

    /// <summary>Whether traces are sent. Defaults to <c>true</c>.</summary>
    public const string Enabled = "Super.OpenTelemetry.Enabled";

    /// <summary>
    /// Name of the backend, such as <c>Grafana Cloud</c>. It supplies paths, the header for the API key and the signals
    /// that the backend accepts. Defaults to <c>Generic OTLP</c>.
    /// </summary>
    public const string Preset = "Super.OpenTelemetry.Preset";

    /// <summary>Base address of the collector. Traces go to <c>v1/traces</c> below it.</summary>
    public const string Endpoint = "Super.OpenTelemetry.Endpoint";

    /// <summary>
    /// Request headers as <c>name=value</c> pairs separated by commas. They usually carry an API key.
    /// Accepted only from the environment, an asset or the Credentials input.
    /// </summary>
    public const string Headers = "Super.OpenTelemetry.Headers";

    /// <summary>
    /// The API key or token alone. The preset knows its header.
    /// Accepted only from the environment, an asset or the Credentials input.
    /// </summary>
    public const string ApiKey = "Super.OpenTelemetry.ApiKey";

    /// <summary>Request compression, <c>gzip</c> or <c>none</c>.</summary>
    public const string Compression = "Super.OpenTelemetry.Compression";

    /// <summary>Time limit in milliseconds for one request with its retries. Zero allows up to one hour.</summary>
    public const string TimeoutMs = "Super.OpenTelemetry.TimeoutMs";

    /// <summary>Value of <c>service.name</c>. Defaults to the process name.</summary>
    public const string ServiceName = "Super.OpenTelemetry.ServiceName";

    /// <summary>More resource attributes in the format of <c>OTEL_RESOURCE_ATTRIBUTES</c>.</summary>
    public const string ResourceAttributes = "Super.OpenTelemetry.ResourceAttributes";

    /// <summary>Whether to add each activity's filtered argument values to its span.</summary>
    public const string CaptureArguments = "Super.OpenTelemetry.CaptureArguments";

    /// <summary>Whether to add filtered exception messages to failed spans.</summary>
    public const string CaptureExceptionMessages = "Super.OpenTelemetry.CaptureExceptionMessages";

    /// <summary>Maximum time in seconds to wait for unsent spans at workflow completion.</summary>
    public const string FlushTimeoutSeconds = "Super.OpenTelemetry.FlushTimeoutSeconds";
}
