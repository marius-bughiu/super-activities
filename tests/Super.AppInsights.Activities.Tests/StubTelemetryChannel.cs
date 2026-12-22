using Microsoft.ApplicationInsights.Channel;

namespace Super.AppInsights.Activities.Tests;

/// <summary>Captures telemetry in memory instead of sending it over the network.</summary>
public sealed class StubTelemetryChannel : ITelemetryChannel
{
    public List<ITelemetry> Sent { get; } = new();

    public bool? DeveloperMode { get; set; }

    public string EndpointAddress { get; set; } = string.Empty;

    public Action? OnSend { get; set; }

    public void Send(ITelemetry item)
    {
        OnSend?.Invoke();
        Sent.Add(item);
    }

    public Action? OnFlush { get; set; }

    public void Flush() => OnFlush?.Invoke();

    public bool Disposed { get; private set; }

    public void Dispose() => Disposed = true;
}
