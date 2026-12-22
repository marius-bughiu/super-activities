using Super.AppInsights.Activities;
using Super.Extensions;
using UiPath.Activities.Api.Base;

[assembly: SuperExtension(typeof(AppInsightsActivityExtension))]

namespace Super.AppInsights.Activities;

/// <summary>Creates Application Insights extensions for self-hosted workflows.</summary>
public static class AppInsights
{
    /// <summary>
    /// Creates a client for the host to pass to <c>UseSuperExtensions</c>. Dispose the client after
    /// its last workflow. The caller retains ownership of a supplied <paramref name="sink"/>.
    /// </summary>
    public static AppInsightsActivityExtension Create(AppInsightsSettings settings, IAppInsightsEventSink? sink = null)
        => new(settings, sink);

    /// <summary>
    /// Creates a client using UiPath Project Settings. Pass it to <c>UseSuperExtensions</c>
    /// and dispose it after its last workflow. The caller owns any supplied sink.
    /// Direct calls to TrackCustomEvent outside a callback use this reader's redaction rules.
    /// Pass the reader to UseSuperExtensions too for workflow-wide filtering.
    /// </summary>
    public static AppInsightsActivityExtension CreateFromProjectSettings(
        IActivitiesSettingsReader reader,
        IAppInsightsEventSink? sink = null)
        => new(AppInsightsSettings.FromProjectSettings(reader), sink, reader, ValueRedaction.FromSettings(reader));
}
