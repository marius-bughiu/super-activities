using System.Activities;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using UiPath.Robot.Activities.Api;
using ActivityContext = System.Activities.ActivityContext;
using TraceActivity = System.Diagnostics.Activity;

namespace Super.Activities;

internal sealed class RetryDiagnostics(string name)
{
    internal static readonly RetryDiagnostics Shared = new("Super.Activities");
    // Publish only successfully initialized instruments. A failed callback during
    // construction must not disable later retries or the other signal.
    private ActivitySource? _source;
    private Counter<long>? _retries;
    private object? _sourceLock;
    private object? _meterLock;
    [ThreadStatic] private static bool _recording;

    private Counter<long> CreateCounter()
    {
        var meter = new Meter(name);
        try { return meter.CreateCounter<long>("super.activities.retries", "{retry}"); }
        catch
        {
            meter.Dispose();
            throw;
        }
    }

    private ActivitySource CreateSource()
    {
        // .NET registers a source before calling ShouldListenTo, so a failed
        // constructor can leave a source behind without returning it to us.
        // Give this attempt its own string instance to identify only that source.
        var identity = new string(name.AsSpan());
        try { return new ActivitySource(identity); }
        catch
        {
            ActivitySource? failed = null;
            using var observer = new ActivityListener
            {
                ShouldListenTo = source =>
                {
                    if (ReferenceEquals(source.Name, identity)) failed ??= source;
                    return false;
                }
            };
            ActivitySource.AddActivityListener(observer);
            failed?.Dispose();
            throw;
        }
    }

    internal void Record(ActivityContext context, int attempt, TimeSpan delay,
        BackoffStrategy strategy, Exception? failure)
    {
        // Synchronous listeners can themselves invoke a workflow during publication.
        if (_recording) return;
        _recording = true;
        try { Write(context, attempt, delay, strategy, failure); }
        finally { _recording = false; }
    }

    private void Write(ActivityContext context, int attempt, TimeSpan delay,
        BackoffStrategy strategy, Exception? failure)
    {
        var reason = failure is null ? "condition" : "exception";
        var policy = strategy switch
        {
            BackoffStrategy.Fixed => "fixed",
            BackoffStrategy.Exponential => "exponential",
            BackoffStrategy.DecorrelatedJitter => "decorrelated_jitter",
            _ => "unknown"
        };
        try
        {
            var runtime = context.GetExtension<IExecutorRuntime>();
            if (runtime?.HasFeature(ExecutorFeatureKeys.LogMessage) == true)
                runtime.LogMessage(new LogMessage
                {
                    EventType = TraceEventType.Warning,
                    Message = FormattableString.Invariant(
                        $"[Super.Activities] Retry With Backoff will retry after attempt {attempt} ({reason}, {policy}, delay {delay.TotalMilliseconds} ms).")
                });
        }
        catch
        {
            // A missing or failing Robot logger must not stop the retry or other signals.
        }

        try
        {
            // Attempt numbers and delays belong only on the event to bound metric cardinality.
            var counter = LazyInitializer.EnsureInitialized(ref _retries, ref _meterLock, CreateCounter);
            counter.Add(1, new("retry.strategy", policy), new("retry.reason", reason));
        }
        catch
        {
            // Meter callbacks run synchronously on the executor thread.
        }

        try
        {
            WriteEvent(attempt, delay, policy, reason);
        }
        catch
        {
            // Activity listeners are optional even when one fails during sampling or export.
        }
    }

    private void WriteEvent(int attempt, TimeSpan delay, string policy, string reason)
    {
        var parent = TraceActivity.Current;
        try
        {
            var source = LazyInitializer.EnsureInitialized(ref _source, ref _sourceLock, CreateSource);
            using var span = source.StartActivity("RetryWithBackoff");
            if (span?.IsAllDataRequested == true)
                span.AddEvent(new ActivityEvent("retry", tags: new ActivityTagsCollection
                {
                    { "retry.attempt", attempt },
                    { "retry.delay_ms", delay.TotalMilliseconds },
                    { "retry.strategy", policy },
                    { "retry.reason", reason }
                }));
        }
        finally
        {
            // A throwing start/stop callback can interrupt the runtime's normal restoration.
            if (TraceActivity.Current != parent) TraceActivity.Current = parent;
        }
    }
}
