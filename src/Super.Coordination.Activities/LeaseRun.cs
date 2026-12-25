using System.Activities;

namespace Super.Coordination.Activities;

/// <summary>What an activity holds, as shown in log lines, errors and telemetry. State of one job has no provider.</summary>
internal sealed record LeaseTarget(CoordinationProvider? Provider, string Primitive, string Key)
{
    internal string ProviderName => Provider switch
    {
        CoordinationProvider.SqlServer => "sql_server",
        CoordinationProvider.Redis => "redis",
        CoordinationProvider.PostgreSql => "postgresql",
        CoordinationProvider.AzureBlob => "azure_blob",
        _ => "in_memory"
    };

    public override string ToString() => $"{Primitive} {ResourceKey.Short(Key)}";
}

/// <summary>State of one execution. It stays in memory, because the activity blocks persistence.</summary>
internal sealed class LeaseRun(LeaseTarget target, LeaseSession session, Clock clock)
{
    private readonly TimeSpan _started = clock.Now;

    internal LeaseTarget Target => target;
    internal LeaseSession Session => session;
    internal TimeSpan Elapsed => clock.Now - _started;

    internal bool Waiting { get; set; }
    internal bool Closing { get; set; }
    internal bool Acquired { get; private set; }

    /// <summary>Whether the lease lasted until it was released, and what went wrong with the release.</summary>
    internal (bool Held, string? Problem) End { get; private set; }

    /// <summary>Thrown after the release. The first failure wins, so the body's own exception is never replaced.</summary>
    internal Exception? Failure { get; set; }

    /// <summary>Records a finished step instead of releasing its claim.</summary>
    internal Func<Task<bool>>? Result { get; set; }

    internal ActivityInstance? Body { get; set; }
    internal ActivityInstance? Watch { get; set; }

    internal async Task AskAsync(TimeSpan wait, CancellationToken cancellation)
    {
        // Stop waiting at once when the job is canceled. Not every driver reacts in time.
        try { Acquired = await session.AcquireAsync(wait, cancellation).WaitAsync(cancellation).ConfigureAwait(false); }
        catch (Exception ex)
        {
            // An error from a canceled step would abort the whole workflow.
            cancellation.ThrowIfCancellationRequested();
            Failure = ex;
        }
    }

    internal async Task EndAsync() => End = await session.EndAsync(Result).ConfigureAwait(false);
}
