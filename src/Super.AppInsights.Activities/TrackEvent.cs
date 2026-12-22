using System.Activities;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Super.Extensions;
using UiPath.Robot.Activities.Api;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.AppInsights.Activities;

/// <summary>
/// Sends an explicit business event through the workflow's App Insights extension or, when
/// absent, a shared sender configured from this Robot's project settings. Automatic argument
/// capture and activity rules do not control these properties. <see cref="ValueRedaction"/>
/// filters recognized sensitive names and types. Keep sensitive data out of names and free text.
/// </summary>
[DisplayName("Track Event")]
[Description("Sends a custom Application Insights event with the given name and properties.")]
public sealed class TrackEvent : CodeActivity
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
    }

    /// <summary>Sends the event using the registered extension or this Robot's project settings.</summary>
    protected override void Execute(CodeActivityContext context)
    {
        var name = context.GetValue(EventName);
        if (string.IsNullOrWhiteSpace(name))
        {
            SuperExtensions.Log(context, AppInsightsActivityExtension.EmptyNameError, TraceEventType.Error);
            return;
        }

        var warnings = context.GetExtension<RunWarnings>();
        var extension = SuperExtensions.ForRun(context).OfType<AppInsightsActivityExtension>().FirstOrDefault();
        if (extension != null)
        {
            if (extension.InactiveReason is { } reason)
                warnings.Skip(context, reason);
            else
                extension.TrackFromActivity(name, Dimensions(context, ValueRedaction.ForRun(context), extension.Dimensions));
            return;
        }

        try
        {
            var runtime = context.GetExtension<IExecutorRuntime>();
            var reader = runtime?.HasFeature(ExecutorFeatureKeys.Settings) == true ? runtime.Settings : null;
            if (!SuperExtensions.IsExtensionAllowed<AppInsightsActivityExtension>(reader))
            {
                warnings.Skip(context, "App Insights is excluded by Allowed extension types.");
                return;
            }

            var settings = reader == null ? new AppInsightsSettings() : AppInsightsSettings.FromProjectSettings(reader);
            if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.InstrumentationKey))
            {
                warnings.Skip(context, settings.Enabled ? AppInsightsActivityExtension.Dormant : AppInsightsActivityExtension.Disabled);
                return;
            }

            using var lease = StandaloneSender.Shared.Acquire(settings, (message, level) =>
                warnings.Configuration(context, message, level));
            if (lease == null)
            {
                warnings.Skip(context, AppInsightsActivityExtension.Dormant);
                return;
            }
            // Without a dispatcher there is no root completion callback.
            var failure = lease.Delivery.TrackAndFlush(name, Dimensions(context, ValueRedaction.FromSettings(reader),
                new AppInsightsDimensions(settings.UseVersionedDimensions)));
            if (failure != null) warnings.Delivery(context, failure);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException or AccessViolationException or ThreadAbortException))
        {
            warnings.Skip(context, "Check the Robot's App Insights project settings.");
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
    internal sealed class RunWarnings
    {
        private int _skipped;
        private int _configuration;
        private int _delivery;

        internal bool FirstSkip() => Interlocked.Exchange(ref _skipped, 1) == 0;

        internal void Skip(ActivityContext context, string reason)
        {
            if (FirstSkip())
                SuperExtensions.Log(context, $"Track Event skipped. {reason}", TraceEventType.Warning);
        }

        internal void Configuration(ActivityContext context, string message, TraceEventType level)
        {
            if (Interlocked.Exchange(ref _configuration, 1) == 0) SuperExtensions.Log(context, message, level);
        }

        internal void Delivery(ActivityContext context, string failure)
        {
            if (Interlocked.Exchange(ref _delivery, 1) == 0)
                SuperExtensions.Log(context, "App Insights " + failure, TraceEventType.Warning);
        }
    }
}
