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
    [RequiredArgument]
    [Description(HandleDescription)]
    public OutArgument<LockHandle?> Handle { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        metadata.AddDefaultExtensionProvider(static () => new KeptLocks());
    }

    private protected override (string, string?, int) Describe(NativeActivityContext context)
    {
        Handle.Set(context, null);
        return ("lock", Resource.Get(context), 1);
    }

    private protected override void OnAcquired(NativeActivityContext context, LeaseRun run)
    {
        context.GetExtension<KeptLocks>()?.Keep(run.Session);
        Handle.Set(context, new LockHandle(run.Target, run.Session));
    }
}
