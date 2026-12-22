using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.Extensibility;
using Super.Extensions;

namespace Super.AppInsights.Activities;

/// <summary>Serializes flushes without ever waiting on the SDK's own send lock on the workflow thread.</summary>
internal sealed class TelemetryDelivery : IDisposable
{
    // The SDK sender retains its diagnostic context. Keep the corresponding owned configuration
    // reachable for shutdown even when the host has already released its extension instance.
    private static readonly ConditionalWeakTable<DeliveryDiagnostics, TelemetryDelivery> Live = new();
    private static readonly DeliveryDiagnostics.Listener Listener = new();
    private static int _stopping;

    private readonly object _gate = new();
    private readonly AppInsightsSettings _settings;
    private readonly TelemetryConfiguration? _owned;
    private readonly TelemetryClient _client;
    private readonly DeliveryDiagnostics _diagnostics = new();
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Batch? _current;
    private Batch? _next;
    private int _tracking;
    private TaskCompletionSource? _trackingDone;
    private bool _pending;
    private bool _disposed;

    static TelemetryDelivery()
    {
        AppDomain.CurrentDomain.ProcessExit += OnExit;
        AssemblyLoadContext.GetLoadContext(typeof(TelemetryDelivery).Assembly)!.Unloading += OnUnload;
    }

    internal TelemetryDelivery(AppInsightsSettings settings, TelemetryConfiguration? configuration)
    {
        _settings = settings;
        if (configuration == null)
        {
            var key = settings.InstrumentationKey!;
            var connection = key.Contains('=') ? key : $"InstrumentationKey={key}";
            // The SDK starts process-wide self diagnostics in its static constructor. Run that
            // outside our AsyncLocal scope or the first plugin to use the SDK cannot unload.
            RuntimeHelpers.RunClassConstructor(typeof(TelemetryConfiguration).TypeHandle);
            _owned = configuration = _diagnostics.Observe(() => new TelemetryConfiguration());
            try { configuration.ConnectionString = connection; }
            catch
            {
                configuration.Dispose();
                throw;
            }
        }
        _client = new TelemetryClient(configuration);
        Live.Add(_diagnostics, this);
    }

    internal void Track(string name, IDictionary<string, string>? properties)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _tracking++;
        }
        try { _client.TrackEvent(name, properties); }
        finally
        {
            lock (_gate)
            {
                if (!_disposed) _pending = true;
                if (--_tracking == 0) _trackingDone?.TrySetResult();
            }
        }
    }

    internal void Flush() => Flush(disposing: false);

    private sealed class Batch
    {
        private int _warned;
        public readonly TaskCompletionSource Completed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void WarnOnce(string message)
        {
            if (Interlocked.Exchange(ref _warned, 1) == 0) Warn(message);
        }
    }

    private Batch? RequestFlush(bool disposing)
    {
        lock (_gate)
        {
            if (_disposed) return null;
            if (disposing)
            {
                _disposed = true;
                if (_tracking > 0)
                {
                    // Finish admitted calls before the final send. Never hold the gate during
                    // TrackEvent or let a blocked channel delay starting the shutdown clock.
                    _trackingDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    _pending = true;
                }
            }
            // An earlier timed-out flush already owns this batch. Never pay its timeout twice.
            if (!_pending)
            {
                if (disposing && _current == null)
                    _ = Task.Run(DisposeConfiguration);
                return null;
            }
            _pending = false;
            // A timed-out send may still hold the SDK's lock. Allow one follow-up batch,
            // without letting the previous batch's failure leak into its result.
            if (_current != null)
            {
                return _next ??= new Batch();
            }
            _current = new Batch();
            _ = Task.Run(Drain);
            return _current;
        }
    }

    private void Flush(bool disposing)
    {
        try
        {
            if (RequestFlush(disposing) is not { } batch) return;
            var seconds = _settings.FlushTimeoutSeconds;
            if (!batch.Completed.Task.Wait(TimeSpan.FromSeconds(seconds)))
                batch.WarnOnce($"flush timed out after {seconds} s. Unsent telemetry may be lost.");
        }
        catch (Exception)
        {
            Warn("could not flush telemetry.");
        }
    }

    private async Task Drain()
    {
        while (true)
        {
            Batch batch;
            Task? tracking;
            lock (_gate)
            {
                batch = _current!;
                tracking = _trackingDone?.Task;
            }
            if (tracking != null) await tracking.ConfigureAwait(false);

            int failure;
            try
            {
                // FlushAsync on InMemoryChannel always reports success. Its cancellation token
                // cannot interrupt an in-flight HTTP send. Only this worker may block on Flush.
                failure = _diagnostics.Observe(() =>
                {
                    _client.Flush();
                    return _diagnostics.TakeFailure();
                });
            }
            catch (Exception)
            {
                failure = _diagnostics.TakeFailure() is > 0 and var status ? status : -1;
            }
            // Report here so shutdown-only sends receive the same diagnostics as root sends.
            if (failure > 0)
                batch.WarnOnce($"ingestion returned HTTP {failure}. Some telemetry may be lost.");
            else if (failure != 0)
                batch.WarnOnce("could not send telemetry.");
            lock (_gate)
            {
                batch.Completed.SetResult();
                _current = _next;
                _next = null;
                if (_current != null) continue;
                if (!_disposed) return;
            }
            DisposeConfiguration();
            return;
        }
    }

    private static void Warn(string message) =>
        SuperRuntime.Log("App Insights " + message, TraceEventType.Warning);

    private void DisposeConfiguration()
    {
        // Disposing the owned channel itself can do synchronous network I/O.
        try { _owned?.Dispose(); }
        catch (Exception) { Warn("could not dispose the telemetry channel."); }
        finally
        {
            Live.Remove(_diagnostics);
            _closed.TrySetResult();
        }
    }

    public void Dispose() => Flush(disposing: true);

    private Task CloseForShutdown()
    {
        // Even when a workflow has already timed out, allow the existing worker to finish its
        // current and queued sends and release the owned SDK channel during the shutdown window.
        RequestFlush(disposing: true);
        return _closed.Task;
    }

    private void ReportShutdownTimeout()
    {
        Batch? batch;
        lock (_gate)
        {
            if (_closed.Task.IsCompleted) return;
            batch = _next ?? _current;
        }
        if (batch != null)
            batch.WarnOnce("shutdown flush timed out. Unsent telemetry may be lost.");
        else
            Warn("shutdown timed out while closing the telemetry channel.");
    }

    private static void OnExit(object? sender, EventArgs args) => Shutdown();
    private static void OnUnload(AssemblyLoadContext context) => Shutdown();

    private static void Shutdown()
    {
        if (Interlocked.Exchange(ref _stopping, 1) != 0) return;
        AppDomain.CurrentDomain.ProcessExit -= OnExit;
        try
        {
            // Multiple clients share one shutdown window. A hard kill cannot be recovered here.
            var clients = Live.Select(pair => pair.Value).ToArray();
            if (clients.Length == 0) return;
            var budget = TimeSpan.FromSeconds(clients.Max(client => client._settings.FlushTimeoutSeconds));
            if (!Task.WaitAll(clients.Select(client => client.CloseForShutdown()).ToArray(), budget))
            {
                foreach (var client in clients) client.ReportShutdownTimeout();
            }
        }
        catch (Exception) { Warn("could not finish the shutdown flush."); }
        finally { Listener.Dispose(); }
    }
}
