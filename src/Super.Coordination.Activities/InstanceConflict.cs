namespace Super.Coordination.Activities;

/// <summary>What Ensure Single Instance does when another job is running.</summary>
public enum InstanceConflict
{
    /// <summary>Skip the body and end this activity successfully.</summary>
    Exit,

    /// <summary>Wait for the other job up to the wait timeout.</summary>
    Wait,

    /// <summary>Throw <see cref="LockNotAcquiredException"/> at once.</summary>
    Fail
}
