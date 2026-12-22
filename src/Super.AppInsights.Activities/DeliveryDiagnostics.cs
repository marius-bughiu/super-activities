using System.Diagnostics.Tracing;

namespace Super.AppInsights.Activities;

/// <summary>Collect only the failure status from this channel's SDK send operations.</summary>
internal sealed class DeliveryDiagnostics
{
    // The SDK's EventSource is process-wide. Its sender task inherits the execution context when
    // InMemoryChannel is created. Explicit flushes also send on the calling worker's context.
    // Pass only a status holder to those tasks, never a workflow, a client or a Robot host.
    private static readonly AsyncLocal<DeliveryDiagnostics?> Current = new();
    private int _failure;

    internal T Observe<T>(Func<T> action)
    {
        var previous = Current.Value;
        Current.Value = this;
        try { return action(); }
        finally { Current.Value = previous; }
    }

    internal int TakeFailure() => Interlocked.Exchange(ref _failure, 0);

    internal sealed class Listener : EventListener
    {
        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "Microsoft-ApplicationInsights-Core")
                EnableEvents(source, EventLevel.Informational);
        }

        protected override void OnEventWritten(EventWrittenEventArgs args)
        {
            if (Current.Value is not { } target) return;

            // CoreEventSource in SDK 2.23.0. Never copy exception messages or response bodies.
            if (args.EventId == 67 && args.Payload is [int status, ..] &&
                status is < 200 or 206 or >= 300) // 206 means only part of the batch succeeded
                Interlocked.CompareExchange(ref target._failure, status == 0 ? -1 : status, 0);
            else if (args.EventId == 24)
                Interlocked.CompareExchange(ref target._failure, -1, 0);
        }
    }
}
