using System.Activities;
using UiPath.Robot.Activities.Api;
using ActivityContext = System.Activities.ActivityContext;

namespace Super.Coordination.Activities;

/// <summary>Rules for the key of a step that all activities for steps share.</summary>
internal static class StepKey
{
    internal const string Primitive = "step";
    internal const string NoBlobs = "Azure Blob can keep locks but no finished steps. Select SQL Server, PostgreSQL or Redis.";

    internal const string KeyDescription = "Business key and name of the step, for example the invoice number plus \"/post\". It is case-sensitive, and only its hash reaches the server and the log.";
    internal const string ScopeDescription = "Global shares the key between all jobs on this server. Queue item limits it to one item and its retries, Job to this job.";
    internal const string QueueItemDescription = "Only for the scope Queue item. Reference of the item, which stays the same when it is retried. Put the queue name into Key, so that an item without a reference is refused.";
    internal const string RetentionDescription = "How long a finished step is remembered, from one minute to 3650 days. After that it can run again.";

    /// <summary>A mistake that is visible without running the workflow.</summary>
    internal static string? Problem(string activity, CoordinationProvider provider, KeyScope scope, Argument? queueItem) =>
        provider == CoordinationProvider.AzureBlob ? $"'{activity}' does not support this provider. {NoBlobs}"
        : scope == KeyScope.QueueItem && queueItem?.Expression is null ? $"'{activity}' needs a Queue item for this key scope."
        : null;

    /// <summary>
    /// The name that is hashed. The length of the owner of the scope keeps its text apart from the key.
    /// All releases must agree on this format, or a finished step would run again.
    /// </summary>
    internal static string Compose(ActivityContext context, string activity, KeyScope scope, string? key, string? queueItem)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException($"'{activity}' needs a key.");
        var (name, owner) = scope switch
        {
            KeyScope.Global => ("global", ""),
            KeyScope.QueueItem => ("queue_item", queueItem),
            KeyScope.Job => ("job", GetJobId(context) is var id && id != Guid.Empty ? id.ToString("N")
                : throw new InvalidOperationException("The Robot did not report a job ID. Use another key scope.")),
            _ => throw new ArgumentOutOfRangeException(nameof(scope), "Unknown key scope.")
        };
        // Without this check all items without a reference would share their keys. It needs the reference alone, so
        // the documentation puts the queue name into the key.
        if (scope == KeyScope.QueueItem && string.IsNullOrWhiteSpace(owner))
            throw new ArgumentException($"'{activity}' needs a queue item. An item without a reference has an empty one.");
        return $"{name}:{owner!.Length}:{owner}:{key}";
    }

    internal static TimeSpan CheckRetention(TimeSpan retention) =>
        retention >= TimeSpan.FromMinutes(1) && retention <= TimeSpan.FromDays(3650) ? retention
            : throw new ArgumentOutOfRangeException(nameof(retention), "Use a retention from one minute to 3650 days.");

    /// <summary>Empty when the host reports none.</summary>
    internal static Guid GetJobId(ActivityContext context)
    {
        try
        {
            var runtime = context.GetExtension<IExecutorRuntime>();
            if (runtime?.HasFeature(ExecutorFeatureKeys.RunningJobInformation) == true)
                return runtime.RunningJobInformation?.JobId ?? Guid.Empty;
        }
        catch (Exception) { }
        return Guid.Empty;
    }
}
