namespace Super.Coordination.Activities;

/// <summary>Which steps share a rate limit or a circuit.</summary>
public enum StateSharing
{
    /// <summary>All jobs that use the same server and database.</summary>
    AllJobs,

    /// <summary>Only this job. The state stays in its memory and needs no server.</summary>
    ThisJob
}
