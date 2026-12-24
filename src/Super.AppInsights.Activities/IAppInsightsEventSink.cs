namespace Super.AppInsights.Activities;

/// <summary>
/// Receives the named events and filtered properties from a self-hosted workflow, one per selected activity
/// and one per explicit call. It does not receive requests, dependencies or exceptions.
/// The caller owns a supplied sink. Each extension serializes TrackEvent and Flush on a worker.
/// A blocked call can outlive the caller's wait. Use a separate sink instance per extension.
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
