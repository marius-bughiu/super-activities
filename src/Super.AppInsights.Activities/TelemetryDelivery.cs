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
    private TaskCompletionSource<int>? _current;
    private TaskCompletionSource<int>? _next;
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
            _owned = configuration = _diagnostics.Observe(() => new TelemetryConfiguration { ConnectionString = connection });
        }
        _client = new TelemetryClient(configuration);
        Live.Add(_diagnostics, this);
    }

    internal void Track(string name, IDictionary<string, string>? properties)
    {
        if (Volatile.Read(ref _disposed)) return;
        _client.TrackEvent(name, properties);
        lock (_gate) _pending = true;
    }

    internal void Flush() => Flush(disposing: false);

    private Task<int>? RequestFlush(bool disposing)
    {
        lock (_gate)
        {
            if (_disposed) return null;
            if (disposing) Volatile.Write(ref _disposed, true);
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
                _next ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
                return _next.Task;
            }
            _current = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Run(Drain);
            return _current.Task;
        }
    }

    private void Flush(bool disposing)
    {
        try
        {
            if (RequestFlush(disposing) is not { } worker) return;
            var seconds = _settings.FlushTimeoutSeconds;
            if (!worker.Wait(TimeSpan.FromSeconds(seconds)))
                Warn($"flush timed out after {seconds} s. Unsent telemetry may be lost.");
            else if (worker.Result is > 0 and var status)
                Warn($"ingestion returned HTTP {status}. Some telemetry may be lost.");
            else if (worker.Result != 0)
                Warn("could not send telemetry.");
        }
        catch (Exception)
        {
            Warn("could not flush telemetry.");
        }
    }

    private void Drain()
    {
        while (true)
        {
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
            lock (_gate)
            {
                _current!.SetResult(failure);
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
            Task.WaitAll(clients.Select(client => client.CloseForShutdown()).ToArray(), budget);
        }
        catch (Exception) { Warn("could not finish the shutdown flush."); }
        finally { Listener.Dispose(); }
    }
}
