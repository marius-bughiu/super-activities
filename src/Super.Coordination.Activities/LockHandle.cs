using System.Runtime.Serialization;

namespace Super.Coordination.Activities;

/// <summary>
/// A lock taken by Acquire Lock. Pass it to Release Lock. It belongs to the running process, so a job
/// cannot be suspended or pass it to an isolated workflow while the lock is held.
/// </summary>
[Serializable]
public sealed class LockHandle : ISerializable
{
    private readonly LeaseSession? _session;

    internal LockHandle(LeaseTarget target, LeaseSession session)
    {
        Target = target;
        _session = session;
    }

    // A handle that comes from a suspended job or another process holds nothing.
    private LockHandle(SerializationInfo info, StreamingContext context) { }

    /// <summary>
    /// True while this job holds the lock. Check it before an important step between Acquire Lock and
    /// Release Lock, because nothing stops the workflow when the lock is lost.
    /// </summary>
    public bool IsHeld => _session?.IsHeld == true;

    internal LeaseTarget? Target { get; }

    internal LeaseSession? Session => _session;

    void ISerializable.GetObjectData(SerializationInfo info, StreamingContext context)
    {
        if (IsHeld)
            throw new InvalidOperationException("A job that holds a lock from Acquire Lock cannot be suspended or pass its " +
                "handle to an isolated workflow. Run Release Lock first.");
    }
}
