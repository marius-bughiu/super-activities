using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Super.Extensions;

namespace Super.AppInsights.Activities;

/// <summary>Serializes flushes without ever waiting on the SDK's own send lock on the workflow thread.</summary>
internal sealed class TelemetryDelivery : IDisposable
{
    // Register by instance, since two callers may share a sink. A live exporter retains
    // its registration until the final send and disposal have finished.
    private static readonly ConditionalWeakTable<object, TelemetryDelivery> Live = new();
    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();
    private static int _stopping;

    private readonly object _gate = new();
    private readonly Action<string, TraceEventType> _log;
    private readonly AppInsightsSettings _settings;
    private readonly IDisposable? _owned;
    private readonly IAppInsightsEventSink _client;
    private readonly object _registration;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Batch? _current;
    private Batch? _next;
    private int _tracking;
    private int _recordFailureReported;
    private TaskCompletionSource? _trackingDone;
    private bool _pending;
    private bool _disposed;

    static TelemetryDelivery()
    {
        var context = AssemblyLoadContext.GetLoadContext(typeof(TelemetryDelivery).Assembly)!;
        if (!context.IsCollectible) AppDomain.CurrentDomain.ProcessExit += OnExit;
        context.Unloading += OnUnload;
    }

    internal TelemetryDelivery(AppInsightsSettings settings, IAppInsightsEventSink sink, bool ownsSink = false,
        bool shared = false)
    {
        // Standalone calls return their own diagnostics. Never cache the first job's logger.
        _log = shared ? static (_, _) => { } : SuperExtensions.CaptureLogger();
        _settings = settings;
        _client = sink;
        _owned = ownsSink ? (IDisposable)sink : null;
        _registration = ownsSink ? ((AzureMonitorEventSink)sink).Lifetime : new object();
        Live.Add(_registration, this);
        if (Volatile.Read(ref _stopping) != 0) RequestFlush(disposing: true);
    }

    internal void Track(string name, IReadOnlyDictionary<string, string>? properties)
        => Record(name, properties, standalone: false);

    // Every standalone caller observes its batch's outcome, even when several jobs share a flush.
    // The calling activity owns warning suppression and the executor. Neither goes into the cache.
    internal string? TrackAndFlush(string name, IReadOnlyDictionary<string, string> properties)
        => Record(name, properties, standalone: true);

    private string? Record(string name, IReadOnlyDictionary<string, string>? properties, bool standalone)
    {
        lock (_gate)
        {
            if (_disposed) return "could not record an event during shutdown.";
            _tracking++;
        }
        Batch? batch = null;
        string? failure = null;
        try { _client.TrackEvent(name, properties ?? Empty); }
        catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException or AccessViolationException or ThreadAbortException))
        {
            // Explicit Track Event activities also use this path outside the dispatcher.
            // Keep the sender available for recovery and never include caller data here.
            failure = "could not record an event. Some telemetry may be lost.";
            if (!standalone && Interlocked.Exchange(ref _recordFailureReported, 1) == 0)
                Warn(failure);
        }
        finally
        {
            lock (_gate)
            {
                if (!_disposed) _pending = true;
                // Claim the batch before another caller can flush it. A shutdown in progress
                // already queued the final batch and waits for admitted calls to finish.
                if (--_tracking == 0) _trackingDone?.TrySetResult();
                if (standalone) batch = _disposed ? _next ?? _current : RequestFlush(disposing: false);
            }
        }
        if (batch != null) WaitForFlush(batch);
        return failure ?? batch?.Warning;
    }

    internal void Flush() => Flush(disposing: false);

    private sealed class Batch(Action<string> warn)
    {
        private string? _warning;
        public string? Warning => Volatile.Read(ref _warning);
        public readonly TaskCompletionSource Completed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void WarnOnce(string message)
        {
            if (Interlocked.CompareExchange(ref _warning, message, null) == null) warn(message);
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
                    _ = Task.Run(DisposeSink);
                return null;
            }
            _pending = false;
            // A timed-out send may still hold the SDK's lock. Allow one follow-up batch,
            // without letting the previous batch's failure leak into its result.
            if (_current != null)
            {
                return _next ??= new Batch(Warn);
            }
            _current = new Batch(Warn);
            // Concurrent workflows can block the pool waiting for their own network
            // continuations. Keep at most one dedicated blocking drain per sender.
            _ = Task.Factory.StartNew(Drain, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return _current;
        }
    }

    private void Flush(bool disposing)
    {
        try
        {
            if (RequestFlush(disposing) is { } batch) WaitForFlush(batch);
        }
        catch (Exception)
        {
            Warn("could not flush telemetry.");
        }
    }

    private void WaitForFlush(Batch batch)
    {
        var seconds = _settings.FlushTimeoutSeconds;
        if (!batch.Completed.Task.Wait(TimeSpan.FromSeconds(seconds)))
            batch.WarnOnce($"flush timed out after {seconds} s. Unsent telemetry may be lost.");
    }

    private void Drain()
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
            tracking?.GetAwaiter().GetResult();

            try
            {
                _client.Flush();
            }
            catch (IngestionException ex)
            {
                batch.WarnOnce($"ingestion returned HTTP {ex.Status}. Some telemetry may be lost.");
            }
            catch (Exception)
            {
                batch.WarnOnce("could not send telemetry.");
            }
            lock (_gate)
            {
                batch.Completed.SetResult();
                _current = _next;
                _next = null;
                if (_current != null) continue;
                if (!_disposed) return;
            }
            DisposeSink();
            return;
        }
    }

    private void Warn(string message) =>
        _log("App Insights " + message, TraceEventType.Warning);

    private void DisposeSink()
    {
        // Disposing the owned sink itself can do synchronous network I/O.
        try { _owned?.Dispose(); }
        catch (Exception) { Warn("could not dispose the telemetry sink."); }
        finally
        {
            Live.Remove(_registration);
            _closed.TrySetResult();
        }
    }

    public void Dispose() => Flush(disposing: true);

    private Task CloseForShutdown()
    {
        // Even when a workflow has already timed out, allow the existing worker to finish its
        // current and queued sends and release the owned sink during the shutdown window.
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
            Warn("shutdown timed out while closing the telemetry sink.");
    }

    private static void OnExit(object? sender, EventArgs args) => Shutdown();
    private static void OnUnload(AssemblyLoadContext context) => Shutdown();

    private static void Shutdown()
    {
        if (Interlocked.Exchange(ref _stopping, 1) != 0) return;
        AppDomain.CurrentDomain.ProcessExit -= OnExit;
        TelemetryDelivery[] clients = [];
        try
        {
            // Multiple clients share one shutdown window. A hard kill cannot be recovered here.
            clients = Live.Select(pair => pair.Value).ToArray();
            if (clients.Length == 0) return;
            var budget = TimeSpan.FromSeconds(clients.Max(client => client._settings.FlushTimeoutSeconds));
            if (!Task.WaitAll(clients.Select(client => client.CloseForShutdown()).ToArray(), budget))
            {
                foreach (var client in clients) client.ReportShutdownTimeout();
            }
        }
        catch (Exception)
        {
            foreach (var client in clients) client.Warn("could not finish the shutdown flush.");
        }
    }
}
