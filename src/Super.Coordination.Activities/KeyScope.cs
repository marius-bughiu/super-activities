namespace Super.Coordination.Activities;

/// <summary>Where an idempotency key is valid. The same key in another scope belongs to another step.</summary>
public enum KeyScope
{
    /// <summary>All jobs that use the same server and database.</summary>
    Global,

    /// <summary>One queue item, including its retries. The Queue item input identifies it.</summary>
    QueueItem,

    /// <summary>One job. A job that is started or restarted later has its own keys.</summary>
    Job
}
