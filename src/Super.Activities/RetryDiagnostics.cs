using System.Activities;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using UiPath.Robot.Activities.Api;
using ActivityContext = System.Activities.ActivityContext;
using TraceActivity = System.Diagnostics.Activity;

namespace Super.Activities;

internal static class RetryDiagnostics
{
    private const string Name = "Super.Activities";
    // Creating a source or instrument can itself invoke a listener. Keep each lazy
    // initialization inside its own failure boundary and never cache a workflow or host.
    private static readonly Lazy<ActivitySource> Source = new(() => new ActivitySource(Name));
    private static readonly Lazy<Counter<long>> Retries = new(() =>
        new Meter(Name).CreateCounter<long>("super.activities.retries", "{retry}"));

    internal static void Record(ActivityContext context, int attempt, TimeSpan delay,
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
            Retries.Value.Add(1, new("retry.strategy", policy), new("retry.reason", reason));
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

    private static void WriteEvent(int attempt, TimeSpan delay, string policy, string reason)
    {
        var parent = TraceActivity.Current;
        try
        {
            using var span = Source.Value.StartActivity("RetryWithBackoff");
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
