namespace Super.AppInsights.Activities;

/// <summary>
/// Receives the named events and filtered properties from a self-hosted workflow.
/// The caller owns a supplied sink. TrackEvent runs on the workflow thread and should return
/// promptly. Flush runs on a worker and may overlap a later TrackEvent or outlive the caller's wait.
/// </summary>
public interface IAppInsightsEventSink
{
    /// <summary>Accepts an explicit event with its filtered custom dimensions.</summary>
    void TrackEvent(string name, IReadOnlyDictionary<string, string> properties);

    /// <summary>
    /// Receives an automatic completion at the UTC time CoreWF created its terminal record.
    /// Existing sinks still receive the event and dimensions through the original method.
    /// Override this overload to preserve the timestamp in a custom destination.
    /// </summary>
    void TrackEvent(string name, IReadOnlyDictionary<string, string> properties, DateTime eventTime)
        => TrackEvent(name, properties);

    /// <summary>Requests delivery of buffered events on the delivery worker.</summary>
    void Flush();
}
