namespace Super.AppInsights.Activities;

/// <summary>
/// Receives the named events and filtered properties from a self-hosted workflow.
/// The caller owns a supplied sink. TrackEvent runs on the workflow thread and should return
/// promptly. Flush runs on a worker and may overlap a later TrackEvent or outlive the caller's wait.
/// </summary>
public interface IAppInsightsEventSink
{
    void TrackEvent(string name, IReadOnlyDictionary<string, string> properties);
    void Flush();
}
