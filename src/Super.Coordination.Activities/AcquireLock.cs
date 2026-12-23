using System.Activities;
using System.ComponentModel;

namespace Super.Coordination.Activities;

/// <summary>
/// Takes the same lock as Lock Scope and keeps it until Release Lock. Prefer Lock Scope, which stops its
/// body when the lock is lost.
/// </summary>
[DisplayName(Name)]
[Description("Takes a lock and keeps it until Release Lock. Prefer Lock Scope when one body can hold the work.")]
public sealed class AcquireLock : CoordinationActivity
{
    internal const string HandleDescription = "The lock for Release Lock. Its IsHeld property tells whether the job still holds the lock.";
    private const string Name = "Acquire Lock";

    /// <summary>Creates an Acquire Lock activity.</summary>
    public AcquireLock() => DisplayName = Name;

    /// <summary>Name that all competing jobs share. It is case-sensitive.</summary>
    [RequiredArgument]
    [Description(ResourceDescription)]
    public InArgument<string> Resource { get; set; } = new();

    /// <summary>The lock for <see cref="ReleaseLock"/>. Its IsHeld property tells whether the job still holds the lock.</summary>
    [Description(HandleDescription)]
    public OutArgument<LockHandle?> Handle { get; set; } = new();

    private protected override (string, string?, int) Describe(NativeActivityContext context)
    {
        if (Handle?.Expression is null)
            throw new InvalidOperationException($"'{DisplayName}' needs a variable for its Handle. Release Lock cannot find the lock without it.");
        Handle.Set(context, null);
        return ("lock", Resource.Get(context), 1);
    }

    private protected override void OnAcquired(NativeActivityContext context, LeaseRun run)
    {
        (context.GetExtension<CoordinationServices>() ?? CoordinationServices.Shared).Keep(run.Session);
        Handle.Set(context, new LockHandle(run.Target, run.Session));
    }
}
