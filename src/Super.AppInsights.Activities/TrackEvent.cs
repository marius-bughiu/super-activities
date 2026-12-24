using System.Activities;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Super.Extensions;
using UiPath.Activities.Api.Base;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.AppInsights.Activities;

/// <summary>
/// Sends an explicit business event through the workflow's App Insights extension or, when
/// absent, a standalone sender configured from the workflow's effective settings. Automatic argument
/// capture skips this activity and its input expressions, even with output capture enabled.
/// The explicit event uses the run's policy independently of activity rules. <see cref="ValueRedaction"/>
/// filters recognized sensitive names, types and values. Keep sensitive data out of names and free text.
/// </summary>
[DisplayName("Track Event")]
[Description("Sends a custom Application Insights event with the given name and properties.")]
public sealed class TrackEvent : CodeActivity, ISuppressArgumentCapture
{
    internal const string EventNameDescription = "Required name of the custom event in Application Insights. Use a nonblank name without sensitive data.";
    internal const string EventPropertiesDescription = "Optional custom dimensions. Each row has a fixed key and a value expression. Keep sensitive data out of both.";

    /// <summary>Creates a Track Event activity with no custom dimensions.</summary>
    public TrackEvent()
    {
        DisplayName = "Track Event";
    }

    /// <summary>Required name of the business event. An empty result logs an error and skips the event.</summary>
    [Description(EventNameDescription)]
    [RequiredArgument]
    public InArgument<string> EventName { get; set; } = new();

    /// <summary>Custom dimensions. Each row has a fixed name and its own typed input expression.</summary>
    [Description(EventPropertiesDescription)]
    [AllowNull]
    public Dictionary<string, InArgument> EventProperties { get; set => field = value ?? new(); } = new();

    /// <summary>Binds the required event name and the input expression for each custom dimension.</summary>
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        var name = new RuntimeArgument(nameof(EventName), typeof(string), ArgumentDirection.In, isRequired: true);
        metadata.Bind(EventName, name);
        metadata.AddArgument(name);
        // Keep property names out of WF's argument namespace, including a row called EventName.
        foreach (var (key, value) in EventProperties)
        {
            if (value == null)
            {
                metadata.AddValidationError("Each Event Properties row needs a value expression.");
                continue;
            }
            var row = new RuntimeArgument($"EventProperties[{key}]", value.ArgumentType, ArgumentDirection.In);
            metadata.Bind(value, row);
            metadata.AddArgument(row);
        }
        metadata.AddDefaultExtensionProvider(static () => new RunWarnings());
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <summary>Sends the event using the registered extension or the current run's settings.</summary>
    protected override void Execute(CodeActivityContext context)
    {
        var warnings = context.GetExtension<RunWarnings>();
        try
        {
            // Disabled discovery must never fall through to a standalone sender.
            if (SuperExtensions.IsDisabled<AppInsightsActivityExtension>(context)) return;

            var name = context.GetValue(EventName);
            if (string.IsNullOrWhiteSpace(name))
            {
                SuperExtensions.LogDiagnostic(context, "SUPER-D020", AppInsightsActivityExtension.EmptyNameError, TraceEventType.Error);
                return;
            }

            var extension = SuperExtensions.ForRun(context).OfType<AppInsightsActivityExtension>().FirstOrDefault();
            if (extension != null)
            {
                if (extension.InactiveReason is { } reason)
                    warnings.Skip(context, reason);
                else
                {
                    var rules = ValueRedaction.ForRun(context);
                    if (!SuperExtensions.IsDisabled<AppInsightsActivityExtension>(context)
                        && rules.RedactEventName(name) is { } safeName)
                        extension.TrackFromActivity(context, safeName, Dimensions(context, rules, extension.Dimensions));
                }
                return;
            }

            var reader = SuperExtensions.SettingsForRun(context);
            if (!SuperExtensions.IsExtensionAllowed<AppInsightsActivityExtension>(reader))
            {
                warnings.Skip(context, "App Insights is excluded by Allowed extension types.");
                return;
            }

            var settings = AppInsightsSettings.FromProjectSettings(reader);
            if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.InstrumentationKey))
            {
                warnings.Skip(context, settings.Enabled ? AppInsightsActivityExtension.Dormant : AppInsightsActivityExtension.Disabled);
                return;
            }
            // Also check when a sender from before the change could be reused.
            if (AzureMonitorEventSink.SdkDisabled)
            {
                warnings.Skip(context, AppInsightsActivityExtension.SdkDisabled);
                return;
            }

            // Some project redaction settings fall back to defaults on a read error.
            // An unresolved asset or denied policy must still prevent delivery.
            var redaction = ValueRedaction.FromSettings(reader);
            if (SuperExtensions.IsDisabled<AppInsightsActivityExtension>(context)
                || redaction.RedactEventName(name) is not { } standaloneName) return;
            using var lease = warnings.SenderFor(settings, reader).Acquire(settings, (message, level) =>
                warnings.Configuration(context, message, level), reader);
            if (lease == null)
            {
                warnings.Skip(context, AppInsightsActivityExtension.Dormant);
                return;
            }
            // Without a dispatcher there is no root completion callback.
            var failure = lease.Delivery.TrackAndFlush(standaloneName, Dimensions(context, redaction,
                new AppInsightsDimensions(settings.UseVersionedDimensions)), context,
                TelemetryOrigin.Current(context) ?? new(CloudRole.Of(context, redaction)));
            if (failure != null) warnings.Delivery(context, failure);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException or AccessViolationException or ThreadAbortException))
        {
            warnings.Skip(context, "Check the Robot's App Insights configuration.");
        }
    }

    private Dictionary<string, string> Dimensions(ActivityContext context, ValueRedaction redaction, AppInsightsDimensions names)
    {
        var properties = EventProperties.ToDictionary(p => p.Key, p => p.Value.Get(context)!);
        var dimensions = AppInsightsActivityExtension.SerializeProperties(properties, redaction, context, names) ?? new();
        names.AddIdentity(dimensions, context.WorkflowInstanceId, SuperExtensions.ContextForRun(context), automatic: false);
        return dimensions;
    }

    // WF supplies a fresh instance per workflow, shared by every Track Event in that workflow.
    internal sealed class RunWarnings : IDisposable
    {
        private int _skipped;
        private int _configuration;
        private int _delivery;
        private StandaloneSender? _principal;
        private IActivitiesSettingsReader? _owner;

        // Two workflows can reference the same application ID and obtain different secrets.
        // Never allow one workflow to use a cached credential from the other.
        internal StandaloneSender SenderFor(AppInsightsSettings settings, IActivitiesSettingsReader? reader)
        {
            if (!string.Equals(settings.Authentication?.Trim(), "ServicePrincipal", StringComparison.OrdinalIgnoreCase))
                return StandaloneSender.Shared;
            // A late Super Initialize can bind new workflow inputs and a fresh resolver.
            if (ReferenceEquals(_owner, reader) && _principal != null) return _principal;
            _principal?.Retire();
            _owner = reader;
            return _principal = new StandaloneSender();
        }

        public void Dispose()
        {
            _principal?.Retire();
            _principal = null;
            _owner = null;
        }

        internal bool FirstSkip() => Interlocked.Exchange(ref _skipped, 1) == 0;

        internal void Skip(ActivityContext context, string reason)
        {
            if (FirstSkip())
                SuperExtensions.LogDiagnostic(context, "SUPER-D020", $"Track Event skipped. {reason}", TraceEventType.Warning);
        }

        internal void Configuration(ActivityContext context, string message, TraceEventType level)
        {
            if (Interlocked.Exchange(ref _configuration, 1) == 0) SuperExtensions.LogDiagnostic(context, "SUPER-D020", message, level);
        }

        internal void Delivery(ActivityContext context, string failure)
        {
            if (Interlocked.Exchange(ref _delivery, 1) == 0)
                SuperExtensions.LogDiagnostic(context, "SUPER-D009", "App Insights " + failure, TraceEventType.Warning);
        }
    }
}
