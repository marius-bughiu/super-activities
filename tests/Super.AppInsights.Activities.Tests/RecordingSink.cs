namespace Super.AppInsights.Activities.Tests;

internal sealed record RecordedEvent(string Name, IReadOnlyDictionary<string, string> Properties);

/// <summary>Records the name and dimensions handed to the exporter, without network I/O.</summary>
internal sealed class RecordingSink : IAppInsightsEventSink, IDisposable
{
    public List<RecordedEvent> Sent { get; } = new();
    public Action? OnSend { get; set; }
    public Action? OnFlush { get; set; }
    public bool Disposed { get; private set; }

    public void TrackEvent(string name, IReadOnlyDictionary<string, string> properties)
    {
        OnSend?.Invoke();
        var snapshot = new RecordedEvent(name, new Dictionary<string, string>(properties, StringComparer.Ordinal));
        lock (Sent) Sent.Add(snapshot);
    }

    public void Flush() => OnFlush?.Invoke();

    public void Dispose() => Disposed = true;
}
