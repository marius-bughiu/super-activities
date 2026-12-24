using System.Activities;
using System.Activities.Tracking;

namespace Super.Extensions;

// Shared by the callbacks for one scheduled instance. Without public hierarchy
// events a whole scope can share the same position, and unscoped calls need none.
internal sealed record ActivityPosition(string? Parent, int? Depth, SuperScopeInfo? Scope);

/// <summary>
/// Passed to <see cref="IActivityExtension.OnActivityStarted"/> / <see cref="IActivityExtension.OnActivityClosed"/>.
/// Scoped to a single extension and a single activity-execution event.
/// </summary>
public sealed class ExtensionExecutionContext
{
    private readonly Activity _activity;
    private readonly IActivityExtension _extension;
    private readonly ActivityPosition? _position;
    private readonly string _name, _id, _instanceId, _typeName;
    private ActivityInfo? _identity;

    internal ExtensionExecutionContext(
        ActivityInfo activity,
        string state,
        RunContext run,
        Activity activityDefinition,
        IActivityExtension extension,
        IReadOnlyDictionary<string, object?> arguments,
        ValueRedaction? redaction = null,
        bool isRoot = false,
        ActivitySettings? settings = null,
        ActivityPosition? position = null,
        DateTime eventTime = default,
        long recordNumber = 0,
        TimeSpan? duration = null, string? safeName = null, bool neverRan = false)
    {
        // A live CoreWF ActivityInfo can recover raw arguments through a new
        // ActivityStateRecord. Retain only strings and materialize metadata on demand.
        _name = safeName ?? activity.Name;
        _id = activity.Id;
        _instanceId = activity.InstanceId;
        _typeName = activity.TypeName;
        State = state;
        _position = position;
        EventTime = eventTime;
        RecordNumber = recordNumber;
        Duration = duration;
        NeverRan = neverRan;
        IsRoot = isRoot;
        Run = run;
        _activity = activityDefinition;
        _extension = extension;
        Arguments = arguments;
        Redaction = redaction ?? ValueRedaction.Default;
        Settings = settings ?? ActivitySettings.Default;
    }

    /// <summary>Detached activity identity with the display name filtered by this run's policy.</summary>
    public ActivityInfo Activity => _identity ??= new(_name, _id, _instanceId, _typeName);

    internal string TypeName => _typeName;
    // For callers that must not allocate for each activity.
    internal string DisplayName => _name;
    internal string DefinitionId => _id;
    internal string InstanceId => _instanceId;
    internal Activity Definition => _activity;

    // Read retained design metadata only when a diagnostic client requests it.
    internal string? DesignId => ActivityIdentity.IdRef(_activity);
    internal Type DefinitionType => _activity.GetType();
    internal bool IsInput(CapturePolicy policy, string name) => policy.IsInput(_activity, name);

    /// <summary>UTC time CoreWF created this state record. Delivery can happen later.</summary>
    public DateTime EventTime { get; }

    /// <summary>Workflow instance sequence number. Filtered records can leave gaps.</summary>
    public long RecordNumber { get; }

    /// <summary>
    /// Time from Executing to this terminal record for the same activity instance. Null on start,
    /// without a matching start time, or if the workflow clock went backwards.
    /// </summary>
    public TimeSpan? Duration { get; }

    // Known only when the dispatcher saw every start. Without that, a missing Duration can have other causes.
    internal bool NeverRan { get; }

    /// <summary>"Executing", "Closed", "Faulted", or "Canceled".</summary>
    public string State { get; }

    /// <summary>Typed state corresponding to <see cref="State"/>.</summary>
    public ActivityState ActivityState => State switch
    {
        ActivityStates.Executing => ActivityState.Executing,
        ActivityStates.Closed => ActivityState.Closed,
        ActivityStates.Faulted => ActivityState.Faulted,
        ActivityStates.Canceled => ActivityState.Canceled,
        _ => ActivityState.Unknown
    };

    /// <summary>Parent activity instance when hierarchy tracking observed the schedule.</summary>
    public string? ParentInstanceId => _position?.Parent;

    /// <summary>Zero at the workflow root. Null when the parent chain was not observed.</summary>
    public int? Depth => _position?.Depth;

    /// <summary>
    /// Nearest enclosing Super Scope at scheduling time. Null outside a scope or when
    /// its schedule was unavailable, for example after a workflow reload.
    /// </summary>
    public SuperScopeInfo? Scope => _position?.Scope;

    /// <summary>Whether this record belongs to the root activity tracked by this dispatcher.</summary>
    public bool IsRoot { get; }

    /// <summary>
    /// Request a flush after the run selects and queues its automatic activity events.
    /// Call at the tracked root even if its own event is hidden. During a terminal callback
    /// the last request per extension wins. Outside that callback the action runs immediately.
    /// </summary>
    public void FlushOnCompletion(Action flush)
    {
        ArgumentNullException.ThrowIfNull(flush);
        if (ReferenceEquals(RuntimeScope.Terminal, this))
            RuntimeScope.Dispatcher!.RequestFlush(_extension, flush);
        else flush();
    }

    /// <summary>Job, workflow and trace identity for this callback.</summary>
    public RunContext Run { get; }

    /// <summary>ID of the workflow instance that produced this record.</summary>
    public Guid WorkflowInstanceId => Run.WorkflowInstanceId;

    /// <summary>The first matching project rule, or the defaults for this run.</summary>
    public ActivitySettings Settings { get; }

    /// <summary>
    /// Filtered input arguments when a capture profile is enabled, otherwise empty. Output and In/Out
    /// arguments are eligible only if the project explicitly enables output capture. There are no
    /// values for an activity the project excludes from logging (<c>excludedLoggedData</c>, or Private), no
    /// argument with a sensitive name, and a value of a sensitive type becomes its marker.
    /// Values are read-only, redacted string snapshots. The object signature preserves binary compatibility.
    /// </summary>
    public IReadOnlyDictionary<string, object?> Arguments { get; }

    /// <summary>This run's policy for additional data. Captured argument values are already formatted.</summary>
    public ValueRedaction Redaction { get; }

    /// <summary>Reads a legacy attached value supplied by a custom host.</summary>
    [Obsolete("Use ExtensionExecutionContext.Settings and the Activity rules project setting.")]
    public T? GetProperty<T>(string name)
    {
        if (ActivityExtensionData.TryGet(_activity, _extension, name, out var value) && value is not null)
        {
            if (value is T typed)
            {
                return typed;
            }
            return (T)Convert.ChangeType(value, typeof(T));
        }

        foreach (var def in _extension.Properties)
        {
            if (def.Name == name)
            {
                return def.DefaultValue is T typedDefault ? typedDefault : default;
            }
        }
        return default;
    }
}
