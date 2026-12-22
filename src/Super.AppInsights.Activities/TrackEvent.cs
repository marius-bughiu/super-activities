using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.AppInsights.Activities;

/// <summary>
/// Sends a custom Application Insights event with the given name and properties, through the App Insights
/// extension attached to this workflow by <c>Super Initialize</c> or its host. Explicit properties
/// are independent of argument capture and its activity exclusions. <see cref="ValueRedaction"/>
/// filters recognized sensitive names and types. Keep sensitive data out of event names and free
/// text. The activity sends nothing when telemetry is dormant or disabled. If the extension is
/// missing, Track Event warns through this workflow's Robot when logging is available.
/// </summary>
[DisplayName("Track Event")]
[Description("Sends a custom Application Insights event with the given name and properties.")]
public sealed class TrackEvent : CodeActivity
{
    public TrackEvent()
    {
        DisplayName = "Track Event";
    }

    /// <summary>Name of the custom event. Falls back to the configured event name when empty.</summary>
    [RequiredArgument]
    public InArgument<string> EventName { get; set; } = new();

    /// <summary>Custom properties attached to the event. Reference-type values are JSON-serialized.</summary>
    public InArgument<Dictionary<string, object>> Properties { get; set; } = new();

    protected override void Execute(CodeActivityContext context)
    {
        var extension = SuperExtensions.ForRun(context).OfType<AppInsightsActivityExtension>().FirstOrDefault();
        if (extension is null)
        {
            SuperExtensions.Log(context,
                "Track Event could not find App Insights for this workflow. Check the project dependency, extension allow-list and Super Initialize.",
                System.Diagnostics.TraceEventType.Warning);
            return;
        }

        // This run's own rules: another workflow in the process may have different project settings.
        extension.TrackCustomEvent(context.GetValue(EventName), context.GetValue(Properties),
            ValueRedaction.ForRun(context), context);
    }
}
