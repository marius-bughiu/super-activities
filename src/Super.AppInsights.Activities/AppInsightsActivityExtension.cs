using System.Activities;
using System.Activities.Tracking;
using Microsoft.ApplicationInsights.Extensibility;
using Super.Extensions;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.AppInsights.Activities;

/// <summary>
/// Sends an Application Insights custom event (named per <see cref="AppInsightsSettings.EventName"/>,
/// "Activity" by default) for observed activity completions when telemetry is enabled and configured.
/// </summary>
public sealed class AppInsightsActivityExtension : IActivityExtension, IDisposable
{
    private readonly AppInsightsSettings _settings;
    private readonly TelemetryDelivery? _delivery;

    /// <summary>
    /// Discovery reads the connection string from <see cref="SuperRuntime.ProjectSettings"/>.
    /// Missing or invalid settings leave the extension registered and dormant.
    /// </summary>
    public AppInsightsActivityExtension()
        : this(ResolveAmbientSettings())
    {
    }

    public AppInsightsActivityExtension(AppInsightsSettings settings, TelemetryConfiguration? configuration = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        if (configuration != null)
        {
            // The caller already configured this client and owns its channel.
            _delivery = new TelemetryDelivery(settings, configuration);
            return;
        }

        if (string.IsNullOrWhiteSpace(settings.InstrumentationKey))
        {
            SuperRuntime.Log("App Insights is dormant. Set Connection string in Project Settings.", TraceEventType.Warning);
            return;
        }

        var connection = AppInsightsConnection.Parse(settings.InstrumentationKey);
        if (connection.Error != null)
        {
            InvalidConnection(connection.Error);
            return;
        }

        try
        {
            _delivery = new TelemetryDelivery(settings, null, connection.Value);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException)
        {
            // The SDK may include the input in its exception message.
            InvalidConnection("The SDK rejected the connection string. Copy it from the resource Overview in Azure.");
            return;
        }

        if (connection.UsesGlobalEndpoint)
            SuperRuntime.Log("App Insights is using the legacy global ingestion endpoint. Copy the full connection string " +
                "from the Application Insights resource Overview in the Azure portal into Project Settings.", TraceEventType.Warning);
    }

    private static void InvalidConnection(string reason)
        => SuperRuntime.Log($"App Insights is dormant. Invalid connection string. {reason}", TraceEventType.Error);

    private static AppInsightsSettings ResolveAmbientSettings()
        => SuperRuntime.ProjectSettings is { } reader
            ? AppInsightsSettings.FromProjectSettings(reader)
            : new AppInsightsSettings();

    public string Name => "AppInsights";

    public Type DeclaringType => typeof(AppInsightsActivityExtension);

    public string XmlNamespace => "clr-namespace:Super.AppInsights.Activities;assembly=Super.AppInsights.Activities";

    public bool AppliesTo(Activity activity) => true;

    public IReadOnlyList<ExtensionPropertyDefinition> Properties { get; } = Array.Empty<ExtensionPropertyDefinition>();

    // A dormant client must not enable workflow-wide capture for other extensions.
    public bool CapturesArguments => _delivery != null && _settings.Enabled && _settings.CaptureArguments;

    public void OnBeforeExecute(ExtensionExecutionContext context)
    {
        // One event per activity run, emitted on completion so the final state is included.
    }

    public void OnAfterExecute(ExtensionExecutionContext context)
    {
        if (_delivery is null || !_settings.Enabled)
        {
            return; // dormant (no instrumentation key, or telemetry disabled)
        }

        var properties = new Dictionary<string, string>
        {
            ["ActivityName"] = context.Activity.Name,
            ["ActivityId"] = context.Activity.Id,
            ["ActivityType"] = context.Activity.TypeName,
            ["ActivityInstanceId"] = context.Activity.InstanceId,
            ["State"] = context.State,
            ["WorkflowInstanceId"] = context.WorkflowInstanceId.ToString(),
        };

        if (_settings.CaptureArguments)
        {
            // The dispatcher already left out excluded activities, outputs, sensitive names and types; the
            // run's rules also treat the arguments as one object (a Key argument that names a secret withholds the
            // Value argument), redact inside values (JSON keys) and cut long ones.
            foreach (var argument in context.Redaction.WriteProperties(context.Arguments, context.Redaction.Format))
            {
                properties["Arg." + argument.Key] = argument.Value;
            }
        }

        _delivery.Track(_settings.EventName, properties);

        if (context.IsRoot && context.State is ActivityStates.Closed or ActivityStates.Faulted or ActivityStates.Canceled)
        {
            _delivery.Flush();
        }
    }

    /// <summary>
    /// Sends a custom event with an explicit name and caller-supplied properties, written under the rules of
    /// the process-wide project settings (<see cref="SuperRuntime.ProjectSettings"/>). Inside a workflow, pass
    /// the run's own rules instead (<see cref="ValueRedaction.ForRun"/>), as the <see cref="TrackEvent"/>
    /// activity does.
    /// </summary>
    public void TrackCustomEvent(string? eventName, IDictionary<string, object>? properties)
        => TrackCustomEvent(eventName, properties, ValueRedaction.FromSettings(SuperRuntime.ProjectSettings));

    /// <summary>
    /// Sends a custom event with an explicit name and caller-supplied properties. Backs the
    /// <see cref="TrackEvent"/> activity. The event name falls back to <see cref="AppInsightsSettings.EventName"/>
    /// when empty. Properties are written under <paramref name="redaction"/>'s rules. No-op when dormant (no
    /// instrumentation key) or disabled.
    /// </summary>
    public void TrackCustomEvent(string? eventName, IDictionary<string, object>? properties, ValueRedaction redaction)
    {
        if (_delivery is null || !_settings.Enabled)
        {
            return; // dormant (no instrumentation key, or telemetry disabled)
        }

        var name = string.IsNullOrWhiteSpace(eventName) ? _settings.EventName : eventName;
        _delivery.Track(name, SerializeProperties(properties, redaction ?? ValueRedaction.Default));
    }

    /// <summary>
    /// Converts caller-supplied property values to the string form App Insights stores, under
    /// <paramref name="redaction"/>'s rules for named values (<see cref="ValueRedaction.WriteProperties"/>): a
    /// property whose name is sensitive or could hide one is dropped, a <c>Value</c> property is withheld when a
    /// <c>Key</c> or <c>Name</c> property names a secret, sensitive types are redacted at any depth, strings and value
    /// types use their invariant string form (dates ISO 8601), tables their shape, and other reference types are
    /// JSON-serialized with sensitive keys redacted. Long values are cut.
    /// </summary>
    internal static Dictionary<string, string>? SerializeProperties(IDictionary<string, object>? properties, ValueRedaction redaction)
    {
        if (properties is null || properties.Count == 0)
        {
            return null;
        }

        var result = new Dictionary<string, string>(properties.Count);
        var named = properties.Select(pair => new KeyValuePair<string, object?>(pair.Key, pair.Value));
        foreach (var pair in redaction.WriteProperties(named, redaction.Serialize))
        {
            result[pair.Key] = pair.Value;
        }
        return result;
    }

    /// <summary>Waits up to the configured timeout for pending telemetry. Delivery is best effort.</summary>
    public void Flush() => _delivery?.Flush();

    public void Dispose() => _delivery?.Dispose();
}
