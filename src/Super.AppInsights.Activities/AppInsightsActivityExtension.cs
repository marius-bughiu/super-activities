using System.Activities;
using System.Activities.Tracking;
using System.Globalization;
using Super.Extensions;
using UiPath.Activities.Api.Base;
using Names = Super.Extensions.TelemetryConventions;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.AppInsights.Activities;

/// <summary>
/// Sends each job to Application Insights as one request, the activities that the project's rules select as
/// dependencies below it and each fault as an exception. Add <c>Hierarchy, Faults</c> under Additional events on
/// Super Initialize for exact nesting and exceptions. With <see cref="AppInsightsSettings.LegacyEvents"/> it also
/// sends the custom event per activity of version 1. A caller-owned sink receives only custom events.
/// </summary>
public sealed class AppInsightsActivityExtension : ISpanSink, IStaticActivityFilter, IDisposable, ISinkExtension, IRunRecordSink,
    IProtectedRecordConsumer
{
    bool ISpanSink.AcceptsSpans => _delivery?.SendsSpans == true && _settings.Enabled;

    void ISpanSink.OnSpan(SpanRecord span) => _delivery?.TrackSpan(span);

    void ISpanSink.FlushSpans() => _delivery?.Flush();

    // Spans bypass the queue's own filter, and an exception's text needs its own switch.
    bool IProtectedRecordConsumer.ProtectRecords => ((ISpanSink)this).AcceptsSpans &&
        (_settings.CaptureArguments || _settings.CaptureExceptionMessages);

    private bool SendsActivityEvents => _settings.LegacyEvents || _delivery?.SendsSpans != true;

    void IRunRecordSink.EnqueueRecord(SinkEvent record) => ((IRunRecordSink)this).TryEnqueueRecord(record);

    bool IRunRecordSink.TryEnqueueRecord(SinkEvent record) =>
        _settings.Enabled && _delivery?.TrackRecord(record) == true;

    string? ISinkExtension.SinkName => _delivery != null && _settings.Enabled ? TelemetryDelivery.SinkName : null;

    void ISinkExtension.RegisterConnectivity(IActivitiesSettingsReader settings)
    {
        if (_settings.Enabled) _delivery?.Ingestion?.Register(settings);
    }

    private readonly AppInsightsSettings _settings;
    private readonly TelemetryDelivery? _delivery;
    private readonly ValueRedaction? _manualRedaction;
    private readonly bool _sdkDisabled;

    /// <summary>
    /// Discovery reads the connection string from <see cref="SuperExtensions.CurrentSettings"/>.
    /// Missing or invalid settings leave the extension registered and dormant.
    /// </summary>
    public AppInsightsActivityExtension()
        : this(ResolveActivationSettings(), null, SuperExtensions.CurrentSettings)
    {
        // Automatic-only workflows need the original diagnostic too. When Track Event is
        // present its WF service shares this warning with calls before or after discovery.
        if (_settings.Enabled && string.IsNullOrWhiteSpace(_settings.InstrumentationKey) &&
            (SuperExtensions.GetActivationExtension<TrackEvent.RunWarnings>()?.FirstSkip() ?? true))
            SuperExtensions.CaptureLogger("SUPER-D020").Invoke(Dormant, TraceEventType.Warning);
    }

    /// <summary>Uses the given settings and an optional caller-owned event sink for this run.</summary>
    public AppInsightsActivityExtension(AppInsightsSettings settings, IAppInsightsEventSink? sink = null)
        : this(settings, sink, null) { }

    internal AppInsightsActivityExtension(AppInsightsSettings settings, IAppInsightsEventSink? sink,
        IActivitiesSettingsReader? configuration, ValueRedaction? manualRedaction = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _manualRedaction = manualRedaction;
        if (sink != null)
        {
            _delivery = new TelemetryDelivery(settings, sink);
            return;
        }

        // A disabled exporter must not start a sender or drain previously stored data.
        if (settings.Enabled && !string.IsNullOrWhiteSpace(settings.InstrumentationKey))
        {
            var log = SuperExtensions.CaptureLogger("SUPER-D020");
            if (AzureMonitorEventSink.SdkDisabled)
            {
                _sdkDisabled = true;
                if (SuperExtensions.GetActivationExtension<TrackEvent.RunWarnings>()?.FirstSkip() ?? true)
                    log(SdkDisabled, TraceEventType.Warning);
                return;
            }
            _delivery = CreateDelivery(settings, log, configuration: configuration);
            if (_delivery is { SendsSpans: false }) log(NoSpans, TraceEventType.Warning);
        }
    }

    internal const string Disabled = "App Insights is disabled for this run.";
    internal const string Dormant = "App Insights is dormant. Check Connection string for this run.";
    internal const string SdkDisabled = "App Insights is off because the environment variable OTEL_SDK_DISABLED is true.";
    internal const string NoSpans = "App Insights cannot send requests and dependencies with the loaded version of " +
        "System.Diagnostics.DiagnosticSource. It sends legacy events instead.";
    internal const string EmptyNameError = "Track Event requires a nonempty Event Name. No event was sent.";
    internal string? InactiveReason => !_settings.Enabled ? Disabled : _delivery != null ? null : _sdkDisabled ? SdkDisabled : Dormant;
    internal AppInsightsDimensions Dimensions => new(_settings.UseVersionedDimensions);

    internal static OutboundHttp? ResolveHttp(IActivitiesSettingsReader? configuration, Action<string, TraceEventType> log)
    {
        try { return OutboundHttp.Resolve(configuration); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            log("App Insights is dormant. Check the outbound HTTP settings and credentials.", TraceEventType.Error);
            return null;
        }
    }

    internal static TelemetryDelivery? CreateDelivery(AppInsightsSettings settings, Action<string, TraceEventType> log,
        bool shared = false, IActivitiesSettingsReader? configuration = null, OutboundHttp? http = null)
    {
        TelemetryDelivery delivery;
        var connection = AppInsightsConnection.Parse(settings.InstrumentationKey!);
        if (connection.Error != null)
        {
            log($"App Insights is dormant. Invalid connection string. {connection.Error}", TraceEventType.Error);
            return null;
        }

        http ??= ResolveHttp(configuration, log);
        if (http == null) return null;
        try
        {
            delivery = new TelemetryDelivery(settings, AzureMonitorEventSink.Create(settings, connection.Value!, http, configuration),
                ownsSink: true, shared: shared)
            {
                Ingestion = new(http, connection.Endpoint!),
            };
        }
        catch (AppInsightsIdentityException ex)
        {
            log($"App Insights is dormant. {ex.Message}", TraceEventType.Error);
            return null;
        }
        catch (Exception ex) when (ex is FileLoadException or FileNotFoundException or TypeLoadException or MissingMethodException)
        {
            log("App Insights is dormant. The Robot could not load an Azure Monitor dependency. " +
                "Check the runtime and System.Diagnostics.DiagnosticSource versions.", TraceEventType.Error);
            return null;
        }
        catch (Exception)
        {
            // Azure SDK and identity exceptions can include the endpoint or input.
            log("App Insights is dormant. Azure Monitor initialization failed. Check the connection string, " +
                "identity settings and storage permissions.", TraceEventType.Error);
            return null;
        }

        if (connection.UsesGlobalEndpoint)
            log("App Insights is using the legacy global ingestion endpoint. Copy the full connection string " +
                "from the Application Insights resource Overview in the Azure portal.", TraceEventType.Warning);
        return delivery;
    }

    private static AppInsightsSettings ResolveActivationSettings()
        => SuperExtensions.CurrentSettings is { } reader
            ? AppInsightsSettings.FromProjectSettings(reader)
            : new AppInsightsSettings();

    /// <summary>Extension name shown in diagnostics.</summary>
    public string Name => "AppInsights";

    /// <summary>Events rejected at queue admission by the final policy check, a full queue or shutdown.</summary>
    public long DroppedEventCount => _delivery?.DroppedCount ?? 0;

    /// <summary>
    /// After disposal, completes when no more calls can reach the sink. Await this before
    /// releasing a caller-owned sink after a timeout. An unresponsive sink can delay completion.
    /// </summary>
    public Task DeliveryCompletion => _delivery?.Completion ?? Task.CompletedTask;

    /// <summary>Owner of the legacy attached members.</summary>
    [Obsolete("Use ExtensionExecutionContext.Settings and the Activity rules project setting.")]
    public Type DeclaringType => typeof(AppInsightsActivityExtension);

    /// <summary>Legacy XAML namespace for the extension.</summary>
    [Obsolete("Use ExtensionExecutionContext.Settings and the Activity rules project setting.")]
    public string XmlNamespace => "clr-namespace:Super.AppInsights.Activities;assembly=Super.AppInsights.Activities";

    /// <summary>Accepts every activity. Activity rules filter the telemetry.</summary>
    public bool AppliesTo(Activity activity) => true;

    /// <summary>No legacy properties are exposed by this extension.</summary>
    [Obsolete("Use ExtensionExecutionContext.Settings and the Activity rules project setting.")]
    public IReadOnlyList<ExtensionPropertyDefinition> Properties { get; } = Array.Empty<ExtensionPropertyDefinition>();

    // A dormant client must not enable workflow-wide capture for other extensions.
    /// <summary>Requests capture only when a configured, enabled sink needs arguments.</summary>
    public bool CapturesArguments => _delivery != null && _settings.Enabled && _settings.CaptureArguments;

    /// <summary>Forwards legacy Executing callbacks to OnActivityStarted.</summary>
    [Obsolete("Use OnActivityStarted.")]
    public void OnBeforeExecute(ExtensionExecutionContext context) => OnActivityStarted(context);

    /// <summary>Forwards legacy terminal callbacks to OnActivityClosed.</summary>
    [Obsolete("Use OnActivityClosed.")]
    public void OnAfterExecute(ExtensionExecutionContext context) => OnActivityClosed(context);

    /// <summary>Observes the start without sending a separate event.</summary>
    public void OnActivityStarted(ExtensionExecutionContext context)
    {
        // Telemetry leaves on completion so that the final state is included.
    }

    /// <summary>Sends the legacy event, if it is on, and requests a flush at the workflow root.</summary>
    public void OnActivityClosed(ExtensionExecutionContext context)
    {
        if (_delivery is null || !_settings.Enabled)
        {
            return; // dormant (no instrumentation key, or telemetry disabled)
        }

        // Observe root completion for flushing even if Track Event itself is the root.
        if (SendsActivityEvents && context.Activity.TypeName != typeof(TrackEvent).FullName && context.Settings.ShouldEmit(context.State)
            && context.Redaction.RedactEventName(_settings.EventName) is { } eventName)
        {
            _delivery.TrackActivity(eventName, ActivityProperties(context), context.EventTime);
        }

        // Even a filtered root can have pending child or explicit Track Event telemetry.
        // Wait for the run's volume decision before draining the sender.
        if (context.IsRoot && context.State is ActivityStates.Closed or ActivityStates.Faulted or ActivityStates.Canceled)
        {
            context.FlushOnCompletion(_delivery.Flush);
        }
    }

    private Dictionary<string, string> ActivityProperties(ExtensionExecutionContext context)
    {
        var names = Dimensions;
        var properties = new Dictionary<string, string>
        {
            [names.Key(Names.ActivityDisplayName)] = context.Activity.Name,
            [names.Key(Names.ActivityId)] = context.Activity.Id,
            [names.Key(Names.ActivityClrType)] = context.Activity.TypeName,
            [names.Key(Names.ActivityInstanceId)] = context.Activity.InstanceId,
            [names.Key(Names.ActivityState)] = context.State,
        };
        names.AddIdentity(properties, context.WorkflowInstanceId, context.Run, automatic: true);
        if (names.Versioned) properties[Names.ActivityType] = ShortName(context.Activity.TypeName);

        if (context.Duration is { } duration)
            properties[names.Key(Names.ActivityDurationMs)] = duration.TotalMilliseconds.ToString(CultureInfo.InvariantCulture);

        if (context.Settings.Milestone is { } milestone && !context.Redaction.IsSensitiveName("Milestone"))
        {
            properties[names.Key(Names.Milestone)] = milestone;
        }

        if (_settings.CaptureArguments)
        {
            // The dispatcher already applied the argument rules, detectors and value limit.
            // Reformatting those strings would truncate markers or tokenize a second time.
            foreach (var (key, value) in context.Arguments)
            {
                properties[names.Key(Names.ArgumentPrefix) + key] = value as string ?? context.Redaction.Format(value);
            }
        }

        return properties;
    }

    private static string ShortName(string clrType)
    {
        // Ignore generic argument assembly names before looking for the innermost type.
        var type = clrType.AsSpan();
        int arguments = type.IndexOf('[');
        if (arguments >= 0) type = type[..arguments];
        type = type[(type.LastIndexOfAny('.', '+') + 1)..];
        int arity = type.IndexOf('`');
        return (arity >= 0 ? type[..arity] : type).ToString();
    }

    private ValueRedaction DefaultRedaction => SuperExtensions.CurrentSettings is { } current
        ? ValueRedaction.FromSettings(current) : _manualRedaction ?? ValueRedaction.Default;

    /// <summary>
    /// Sends a custom event under the active callback settings (<see cref="SuperExtensions.CurrentSettings"/>).
    /// Outside a callback, uses the rules from <see cref="AppInsights.CreateFromProjectSettings"/> or the
    /// default policy. Inside an activity pass the run's rules (<see cref="ValueRedaction.ForRun"/>), as
    /// the <see cref="TrackEvent"/> activity does.
    /// </summary>
    public void TrackCustomEvent(string? eventName, IDictionary<string, object>? properties)
        => TrackCustomEvent(eventName, properties, DefaultRedaction);

    /// <summary>
    /// Sends an explicitly named event under the supplied redaction rules. Empty names are rejected.
    /// </summary>
    public void TrackCustomEvent(string? eventName, IDictionary<string, object>? properties, ValueRedaction redaction)
    {
        if (string.IsNullOrWhiteSpace(eventName))
        {
            SuperExtensions.CaptureLogger("SUPER-D020").Invoke(EmptyNameError, TraceEventType.Error);
            return;
        }
        if (InactiveReason != null) return;
        redaction ??= DefaultRedaction;
        if (redaction.RedactEventName(eventName) is not { } safeName) return;
        var names = Dimensions;
        var dimensions = SerializeProperties(properties, redaction, names: names);
        if (names.Versioned) (dimensions ??= new())[Names.SchemaVersion] = TelemetrySchema.Version;
        _delivery!.TrackExplicit(safeName, dimensions, redaction);
    }

    internal void TrackFromActivity(ActivityContext context, string name, Dictionary<string, string> dimensions) =>
        _delivery!.TrackExplicit(name, dimensions, context);

    /// <summary>
    /// Converts caller-supplied property values to the string form App Insights stores, under
    /// <paramref name="redaction"/>'s rules for named values (<see cref="ValueRedaction.SerializeProperties"/>). A
    /// property whose name is sensitive or could hide one is dropped, a <c>Value</c> property is withheld when a
    /// <c>Key</c> or <c>Name</c> property names a secret, sensitive types are redacted at any depth, strings and value
    /// types use their invariant string form (dates ISO 8601), tables their shape, and other reference types are
    /// JSON-serialized with sensitive keys redacted. Long values are cut.
    /// </summary>
    internal static Dictionary<string, string>? SerializeProperties(IDictionary<string, object>? properties,
        ValueRedaction redaction, ActivityContext? context = null, AppInsightsDimensions names = default)
    {
        if (properties is null || properties.Count == 0)
        {
            return null;
        }

        var result = new Dictionary<string, string>(properties.Count);
        var named = properties.Select(pair => new KeyValuePair<string, object?>(pair.Key, pair.Value));
        // Never retain an ActivityContext in the sender. Only the synchronous serializer needs it.
        foreach (var pair in redaction.SerializeProperties(named, context))
        {
            result[names.Property(pair.Key)] = pair.Value;
        }
        return result;
    }

    /// <summary>Waits up to the configured timeout for pending telemetry. Delivery is best effort.</summary>
    public void Flush() => _delivery?.Flush();

    /// <summary>Releases this extension’s delivery resources. The caller retains ownership of a supplied sink.</summary>
    public void Dispose() => _delivery?.Dispose();
}
