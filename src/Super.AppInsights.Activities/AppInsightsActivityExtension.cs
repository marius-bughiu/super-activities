using System.Activities;
using System.Activities.Tracking;
using Super.Extensions;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.AppInsights.Activities;

/// <summary>
/// Sends an Application Insights custom event (named per <see cref="AppInsightsSettings.EventName"/>,
/// "Activity" by default) for activity completions selected by the project's activity rules
/// when telemetry is enabled and configured.
/// </summary>
public sealed class AppInsightsActivityExtension : IActivityExtension, IDisposable
{
    private readonly AppInsightsSettings _settings;
    private readonly TelemetryDelivery? _delivery;

    /// <summary>
    /// Discovery reads the connection string from <see cref="SuperExtensions.CurrentSettings"/>.
    /// Missing or invalid settings leave the extension registered and dormant.
    /// </summary>
    public AppInsightsActivityExtension()
        : this(ResolveActivationSettings())
    {
    }

    public AppInsightsActivityExtension(AppInsightsSettings settings, IAppInsightsEventSink? sink = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        if (sink != null)
        {
            _delivery = new TelemetryDelivery(settings, sink);
            return;
        }

        // A disabled exporter must not start a sender or drain previously stored data.
        if (!settings.Enabled) return;

        if (string.IsNullOrWhiteSpace(settings.InstrumentationKey))
        {
            SuperExtensions.CaptureLogger().Invoke("App Insights is dormant. Set Connection string in Project Settings.", TraceEventType.Warning);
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
            _delivery = new TelemetryDelivery(settings, AzureMonitorEventSink.Create(settings, connection.Value!), ownsSink: true);
        }
        catch (AppInsightsIdentityException ex)
        {
            SuperExtensions.CaptureLogger().Invoke($"App Insights is dormant. {ex.Message}", TraceEventType.Error);
            return;
        }
        catch (Exception ex) when (ex is FileLoadException or FileNotFoundException or TypeLoadException or MissingMethodException)
        {
            SuperExtensions.CaptureLogger().Invoke("App Insights is dormant. The Robot could not load an Azure Monitor dependency. " +
                "Check the runtime and System.Diagnostics.DiagnosticSource versions.", TraceEventType.Error);
            return;
        }
        catch (Exception)
        {
            // Azure SDK and identity exceptions can include the endpoint or input.
            SuperExtensions.CaptureLogger().Invoke("App Insights is dormant. Azure Monitor initialization failed. Check the connection string, " +
                "identity settings and storage permissions.", TraceEventType.Error);
            return;
        }

        if (connection.UsesGlobalEndpoint)
            SuperExtensions.CaptureLogger().Invoke("App Insights is using the legacy global ingestion endpoint. Copy the full connection string " +
                "from the Application Insights resource Overview in the Azure portal into Project Settings.", TraceEventType.Warning);
    }

    private static void InvalidConnection(string reason)
        => SuperExtensions.CaptureLogger().Invoke($"App Insights is dormant. Invalid connection string. {reason}", TraceEventType.Error);

    private static AppInsightsSettings ResolveActivationSettings()
        => SuperExtensions.CurrentSettings is { } reader
            ? AppInsightsSettings.FromProjectSettings(reader)
            : new AppInsightsSettings();

    public string Name => "AppInsights";

    [Obsolete("Use ExtensionExecutionContext.Settings and the Activity rules project setting.")]
    public Type DeclaringType => typeof(AppInsightsActivityExtension);

    [Obsolete("Use ExtensionExecutionContext.Settings and the Activity rules project setting.")]
    public string XmlNamespace => "clr-namespace:Super.AppInsights.Activities;assembly=Super.AppInsights.Activities";

    public bool AppliesTo(Activity activity) => true;

    [Obsolete("Use ExtensionExecutionContext.Settings and the Activity rules project setting.")]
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

        if (context.Settings.ShouldEmit(context.State))
        {
            _delivery.Track(_settings.EventName, ActivityProperties(context));
        }

        // Even a filtered root can have pending child or explicit Track Event telemetry.
        if (context.IsRoot && context.State is ActivityStates.Closed or ActivityStates.Faulted or ActivityStates.Canceled)
        {
            _delivery.Flush();
        }
    }

    private Dictionary<string, string> ActivityProperties(ExtensionExecutionContext context)
    {
        var properties = new Dictionary<string, string>
        {
            ["ActivityName"] = context.Activity.Name,
            ["ActivityId"] = context.Activity.Id,
            ["ActivityType"] = context.Activity.TypeName,
            ["ActivityInstanceId"] = context.Activity.InstanceId,
            ["State"] = context.State,
            ["WorkflowInstanceId"] = context.WorkflowInstanceId.ToString(),
        };

        if (context.Settings.Milestone is { } milestone && !context.Redaction.IsSensitiveName("Milestone"))
        {
            properties["Milestone"] = context.Redaction.Format(milestone);
        }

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

        return properties;
    }

    /// <summary>
    /// Sends a custom event with an explicit name and caller-supplied properties, written under the rules of
    /// the active callback settings (<see cref="SuperExtensions.CurrentSettings"/>). Inside a workflow, pass
    /// the run's own rules instead (<see cref="ValueRedaction.ForRun"/>), as the <see cref="TrackEvent"/>
    /// activity does.
    /// </summary>
    public void TrackCustomEvent(string? eventName, IDictionary<string, object>? properties)
        => TrackCustomEvent(eventName, properties, ValueRedaction.FromSettings(SuperExtensions.CurrentSettings));

    /// <summary>
    /// Sends a custom event with an explicit name and caller-supplied properties. Backs the
    /// <see cref="TrackEvent"/> activity. The event name falls back to <see cref="AppInsightsSettings.EventName"/>
    /// when empty. Properties are written under <paramref name="redaction"/>'s rules. No-op when dormant (no
    /// instrumentation key) or disabled.
    /// </summary>
    public void TrackCustomEvent(string? eventName, IDictionary<string, object>? properties, ValueRedaction redaction)
        => TrackCustomEvent(eventName, properties, redaction, null);

    internal void TrackCustomEvent(string? eventName, IDictionary<string, object>? properties,
        ValueRedaction redaction, ActivityContext? context)
    {
        if (_delivery is null || !_settings.Enabled)
        {
            return; // dormant (no instrumentation key, or telemetry disabled)
        }

        var name = string.IsNullOrWhiteSpace(eventName) ? _settings.EventName : eventName;
        _delivery.Track(name, SerializeProperties(properties, redaction ?? ValueRedaction.Default, context));
    }

    /// <summary>
    /// Converts caller-supplied property values to the string form App Insights stores, under
    /// <paramref name="redaction"/>'s rules for named values (<see cref="ValueRedaction.WriteProperties"/>): a
    /// property whose name is sensitive or could hide one is dropped, a <c>Value</c> property is withheld when a
    /// <c>Key</c> or <c>Name</c> property names a secret, sensitive types are redacted at any depth, strings and value
    /// types use their invariant string form (dates ISO 8601), tables their shape, and other reference types are
    /// JSON-serialized with sensitive keys redacted. Long values are cut.
    /// </summary>
    internal static Dictionary<string, string>? SerializeProperties(IDictionary<string, object>? properties,
        ValueRedaction redaction, ActivityContext? context = null)
    {
        if (properties is null || properties.Count == 0)
        {
            return null;
        }

        var result = new Dictionary<string, string>(properties.Count);
        var named = properties.Select(pair => new KeyValuePair<string, object?>(pair.Key, pair.Value));
        // Never retain an ActivityContext in the sender. Only the synchronous serializer needs it.
        foreach (var pair in redaction.WriteProperties(named,
            context == null ? redaction.Serialize : value => redaction.SerializeForRun(context, value)))
        {
            result[pair.Key] = pair.Value;
        }
        return result;
    }

    /// <summary>Waits up to the configured timeout for pending telemetry. Delivery is best effort.</summary>
    public void Flush() => _delivery?.Flush();

    public void Dispose() => _delivery?.Dispose();
}
