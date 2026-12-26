namespace Super.OpenTelemetry.Activities;

/// <summary>
/// The active workflow instances of each job in this process. A workflow can run others as instances of their own, for
/// example through a WorkflowInvoker. They belong to the same job, so only the one that began first measures it.
/// </summary>
internal static class JobRuns
{
    private static readonly Dictionary<Guid, (object First, HashSet<object> All)> Active = new();

    /// <summary>False if another instance of the job was already active.</summary>
    internal static bool Enter(Guid job, object run)
    {
        lock (Active)
        {
            if (!Active.TryGetValue(job, out var runs)) Active.Add(job, runs = (run, new(ReferenceEqualityComparer.Instance)));
            runs.All.Add(run);
            return ReferenceEquals(runs.First, run);
        }
    }

    internal static void Leave(Guid job, object run)
    {
        lock (Active)
            if (Active.TryGetValue(job, out var runs) && runs.All.Remove(run) && runs.All.Count == 0) Active.Remove(job);
    }
}
