using System.Activities;
using System.Activities.Tracking;

namespace Super.Extensions;

/// <summary>
/// Passed to <see cref="IActivityExtension.OnActivityStarted"/> / <see cref="IActivityExtension.OnActivityClosed"/>.
/// Scoped to a single extension and a single activity-execution event.
/// </summary>
public sealed class ExtensionExecutionContext
{
    private readonly Activity _activity;
    private readonly IActivityExtension _extension;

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
        string? parentInstanceId = null,
        int? depth = null,
        DateTime eventTime = default,
        long recordNumber = 0,
        TimeSpan? duration = null)
    {
        Activity = activity;
        State = state;
        ParentInstanceId = parentInstanceId;
        Depth = depth;
        EventTime = eventTime;
        RecordNumber = recordNumber;
        Duration = duration;
        IsRoot = isRoot;
        Run = run;
        _activity = activityDefinition;
        _extension = extension;
        Arguments = arguments;
        Redaction = redaction ?? ValueRedaction.Default;
        Settings = settings ?? ActivitySettings.Default;
    }

    /// <summary>Identity of the activity (Name / Id / TypeName / InstanceId).</summary>
    public ActivityInfo Activity { get; }

    /// <summary>UTC time CoreWF created this state record. Delivery can happen later.</summary>
    public DateTime EventTime { get; }

    /// <summary>Workflow instance sequence number. Filtered records can leave gaps.</summary>
    public long RecordNumber { get; }

    /// <summary>
    /// Time from Executing to this terminal record for the same activity instance. Null on start,
    /// without a matching start time, or if the workflow clock went backwards.
    /// </summary>
    public TimeSpan? Duration { get; }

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
    public string? ParentInstanceId { get; }

    /// <summary>Zero at the workflow root. Null when the parent chain was not observed.</summary>
    public int? Depth { get; }

    /// <summary>Whether this record belongs to the root activity tracked by this dispatcher.</summary>
    public bool IsRoot { get; }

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
    /// argument with a sensitive name, and a value of a sensitive type replaced by its marker. Other values are
    /// the live objects, with whatever they hold: a list of credentials is still a list of credentials. Turn a
    /// value into a string with <see cref="Redaction"/> before sending it anywhere.
    /// </summary>
    public IReadOnlyDictionary<string, object?> Arguments { get; }

    /// <summary>This run's rules for writing values safely: use <see cref="ValueRedaction.Format"/> on argument values.</summary>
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
