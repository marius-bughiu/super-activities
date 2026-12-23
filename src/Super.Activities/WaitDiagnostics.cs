using System.Activities;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using UiPath.Robot.Activities.Api;
using ActivityContext = System.Activities.ActivityContext;
using TraceActivity = System.Diagnostics.Activity;

namespace Super.Activities;

// Reports a wait between two attempts. Each scope has its own signal names on the package's
// source and meter. Log queries, listeners and dashboards match those names, so keep them stable.
internal sealed class WaitDiagnostics(string name, string span, string item, string counter, string message, TraceEventType level)
{
    internal static readonly WaitDiagnostics Retry = new("Super.Activities", "RetryWithBackoff", "retry",
        "super.activities.retries", "Retry With Backoff will retry after attempt", TraceEventType.Warning);
    // A value that is not ready yet is the normal case and stays below the default log level.
    internal static readonly WaitDiagnostics Poll = new("Super.Activities", "PollUntil", "poll",
        "super.activities.polls", "Poll Until is not ready after attempt", TraceEventType.Verbose);
    // Publish only successfully initialized instruments. A failed callback during
    // construction must not disable later waits or the other signal.
    private ActivitySource? _source;
    private Counter<long>? _waits;
    private object? _sourceLock;
    private object? _meterLock;
    [ThreadStatic] private static bool _recording;

    private Counter<long> CreateCounter()
    {
        var meter = new Meter(name);
        try { return meter.CreateCounter<long>(counter, "{" + item + "}"); }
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
                    EventType = level,
                    Message = FormattableString.Invariant(
                        $"[Super.Activities] {message} {attempt} ({reason}, {policy}, delay {delay.TotalMilliseconds} ms).")
                });
        }
        catch
        {
            // A missing or failing Robot logger must not stop the scope or other signals.
        }

        try
        {
            // Attempt numbers and delays belong only on the event to bound metric cardinality.
            var waits = LazyInitializer.EnsureInitialized(ref _waits, ref _meterLock, CreateCounter);
            waits.Add(1, new(item + ".strategy", policy), new(item + ".reason", reason));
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
            using var activity = source.StartActivity(span);
            if (activity?.IsAllDataRequested == true)
                activity.AddEvent(new ActivityEvent(item, tags: new ActivityTagsCollection
                {
                    { item + ".attempt", attempt },
                    { item + ".delay_ms", delay.TotalMilliseconds },
                    { item + ".strategy", policy },
                    { item + ".reason", reason }
                }));
        }
        finally
        {
            // A throwing start/stop callback can interrupt the runtime's normal restoration.
            if (TraceActivity.Current != parent) TraceActivity.Current = parent;
        }
    }
}
