using System.Activities;
using System.Runtime.Serialization;

namespace Super.Extensions;

/// <summary>
/// Checks direct children before <see cref="SuperScope"/> schedules them. Register through
/// <see cref="SuperInitialize"/> or the host's UseSuperExtensions call. The default tracking
/// filter declines all ordinary tracking callbacks and does not affect interception.
/// </summary>
public interface ISuperScopeInterceptor : IActivityExtension
{
    bool IActivityExtension.AppliesTo(Activity activity) => false;

    /// <summary>
    /// Decide once per attempt, in registration order. A denial, null or ordinary exception
    /// prevents scheduling. Keep checks synchronous, short and free of side effects.
    /// </summary>
    SuperScopeDecision BeforeSchedule(SuperScopeContext context);
}

/// <summary>
/// The child about to run, before argument evaluation. ChildId identifies the definition.
/// DisplayName is filtered by the run's redaction policy. Attempt starts at one.
/// </summary>
public sealed record SuperScopeContext(RunContext Run, SuperScopeInfo Scope, string ChildId,
    Type ChildType, string DisplayName, int Attempt);

/// <summary>One scope instance in the current workflow. Safe to retain independently of the executor.</summary>
[DataContract]
public sealed class SuperScopeInfo : IExecutionProperty
{
    internal const string Key = "io.github.marius_bughiu.super.scope";

    internal SuperScopeInfo(string instanceId, SuperScopeInfo? parent)
    {
        InstanceId = instanceId;
        Parent = parent;
    }

    /// <summary>The workflow-local activity instance ID of this Super Scope.</summary>
    [DataMember]
    public string InstanceId { get; private set; }

    /// <summary>The next outer Super Scope, including across intermediate containers.</summary>
    [DataMember]
    public SuperScopeInfo? Parent { get; private set; }

    // WF owns the property chain. Never export scope state to the executing thread.
    void IExecutionProperty.SetupWorkflowThread() { }
    void IExecutionProperty.CleanupWorkflowThread() { }
}

public static partial class SuperExtensions
{
    /// <summary>Find the innermost Super Scope of a running activity. Null outside a scope.</summary>
    public static SuperScopeInfo? ScopeForRun(ActivityContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ExecutionProperties(context).Find(SuperScopeInfo.Key) as SuperScopeInfo;
    }
}

/// <summary>Whether to run a child, stop it or observe its outcome before the workflow continues.</summary>
public sealed class SuperScopeDecision
{
    private SuperScopeDecision(Func<SuperScopeResult, SuperScopeAction>? after) => After = after;
    internal Func<SuperScopeResult, SuperScopeAction>? After { get; }

    /// <summary>Proceed to the next check without registering a completion callback.</summary>
    public static SuperScopeDecision Allow { get; } = new(null);

    /// <summary>Stop this scope with a catchable <see cref="SuperPolicyViolationException"/>.</summary>
    public static SuperScopeDecision Deny { get; } = new(null);

    /// <summary>
    /// Register a per-attempt callback. Wrappers unwind in reverse order, even when a later
    /// interceptor denies the attempt. A live wrapper prevents workflow persistence.
    /// </summary>
    public static SuperScopeDecision Wrap(Func<SuperScopeResult, SuperScopeAction> after) =>
        new(after ?? throw new ArgumentNullException(nameof(after)));
}

/// <summary>Outcome of one attempt, including the time spent waiting for asynchronous work.</summary>
/// <param name="Outcome">The first terminal outcome observed by the scope.</param>
/// <param name="Duration">Monotonic time from scheduling to completion or fault. Zero on denial.</param>
/// <param name="FaultType">The exception type on a fault. No exception object or message is exposed.</param>
public sealed record SuperScopeResult(SuperScopeOutcome Outcome, TimeSpan Duration, Type? FaultType);

/// <summary>What ended a wrapped attempt.</summary>
public enum SuperScopeOutcome
{
    /// <summary>The child closed successfully.</summary>
    Closed,
    /// <summary>A fault reached the scope before propagation or retry.</summary>
    Faulted,
    /// <summary>The scope or child was canceled.</summary>
    Canceled,
    /// <summary>A subsequent check prevented scheduling.</summary>
    Denied,
    /// <summary>The workflow aborted with a live wrapper.</summary>
    Aborted
}

/// <summary>Response to an attempt. A wrapper cannot suppress a fault or override a denial.</summary>
public enum SuperScopeAction
{
    /// <summary>Accept the outcome, including normal propagation of a fault.</summary>
    Continue,
    /// <summary>
    /// Request a fresh attempt for an eligible fault. Only repeat idempotent work.
    /// Super Scope permits at most three attempts, including the first.
    /// </summary>
    Retry
}

/// <summary>Super Scope could not authorize a direct child. Catch this around the scope.</summary>
[Serializable]
public sealed class SuperPolicyViolationException : InvalidOperationException
{
    internal SuperPolicyViolationException(string childId) :
        base("Super Scope denied the activity before it could start.") => ChildId = childId;

    /// <summary>Workflow definition ID of the denied child.</summary>
    public string ChildId { get; }

    // CoreWF can persist the exception itself when a typed Catch reaches a bookmark.
    private SuperPolicyViolationException(SerializationInfo info, StreamingContext context) : base(info, context) =>
        ChildId = info.GetString(nameof(ChildId)) ?? throw new SerializationException("Missing child ID.");

    /// <summary>Preserves the blocked workflow step when a host persists a Catch handler.</summary>
    public override void GetObjectData(SerializationInfo info, StreamingContext context)
    {
        base.GetObjectData(info, context);
        info.AddValue(nameof(ChildId), ChildId);
    }
}
