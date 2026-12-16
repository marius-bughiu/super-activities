using System.Activities;
using System.Activities.Tracking;

namespace Super.Extensions;

/// <summary>
/// Observes every activity state transition and dispatches before/after hooks to the registered
/// extensions that apply to each activity. Records carry only activity identity (the activity
/// definition reference is internal to the runtime), so we map <c>record.Activity.Id</c> back to the
/// <see cref="Activity"/> using a tree map built from <see cref="WorkflowInspectionServices"/>.
/// </summary>
/// <remarks>
/// No exception may leave <see cref="Track"/>. CoreWF aborts the workflow instance when an ordinary
/// exception escapes it (a Try Catch in the workflow cannot handle that abort), and hangs the run when
/// a fatal one does (see <see cref="ExceptionGuard"/>). So every call into an extension is guarded on its
/// own, failures are counted per extension in <see cref="Failures"/>, and an extension that keeps
/// failing, or throws a fatal exception, is disabled for the rest of the run.
/// </remarks>
internal sealed class ExtensionDispatchTrackingParticipant : TrackingParticipant
{
    private static readonly IReadOnlyDictionary<string, object?> EmptyArguments =
        new Dictionary<string, object?>();

    private readonly Activity _root;
    private readonly bool _captureArguments;
    private readonly Func<Activity, IEnumerable<Activity>> _getChildren;
    private readonly object _gate = new();
    private Dictionary<string, Activity>? _byId;

    public ExtensionDispatchTrackingParticipant(Activity root, bool captureArguments)
        : this(root, captureArguments, new ExtensionFailureTracker(SuperExtensionsSettings.ReadFailureThreshold(SuperRuntime.ProjectSettings)))
    {
    }

    /// <param name="root">The root activity of the workflow being tracked.</param>
    /// <param name="captureArguments">Whether to request argument values in the tracking profile.</param>
    /// <param name="failures">Failure accounting for this run.</param>
    /// <param name="getChildren">Child enumeration for the activity map; tests replace it to inject failures.</param>
    internal ExtensionDispatchTrackingParticipant(
        Activity root,
        bool captureArguments,
        ExtensionFailureTracker failures,
        Func<Activity, IEnumerable<Activity>>? getChildren = null)
    {
        _root = root ?? throw new ArgumentNullException(nameof(root));
        _captureArguments = captureArguments;
        Failures = failures ?? throw new ArgumentNullException(nameof(failures));
        _getChildren = getChildren ?? WorkflowInspectionServices.GetActivities;
        if (captureArguments)
        {
            TrackingProfile = BuildCaptureProfile();
        }
    }

    /// <summary>Failure counts and circuit-breaker state for this run.</summary>
    internal ExtensionFailureTracker Failures { get; }

    /// <summary>Whether this dispatcher asks CoreWF for argument values. Fixed once tracking starts.</summary>
    internal bool CapturesArguments => _captureArguments;

    private volatile bool _stopped;

    /// <summary>
    /// Makes the participant ignore every record from now on. Used when the attach fails after the
    /// participant may already sit in a tracking provider, so a failed attach delivers nothing.
    /// </summary>
    internal void Stop() => _stopped = true;

    protected override void Track(TrackingRecord record, TimeSpan timeout)
    {
        if (_stopped)
        {
            return;
        }

        try
        {
            Dispatch(record);
        }
        catch (Exception ex)
        {
            // Last line of defence: the per-call guards below should already have contained it.
            try
            {
                Failures.RecordDispatcherFailure(nameof(Track), ex);
            }
            catch
            {
                // Reporting must not turn a contained failure into an abort or a hang.
            }
        }
    }

    private void Dispatch(TrackingRecord record)
    {
        if (record is not ActivityStateRecord asr)
        {
            return;
        }

        var map = EnsureMap();
        if (!map.TryGetValue(asr.Activity.Id, out var activity))
        {
            return;
        }

        bool isBefore = string.Equals(asr.State, ActivityStates.Executing, StringComparison.Ordinal);
        IReadOnlyDictionary<string, object?>? arguments = null;

        foreach (var ext in SuperExtensions.All)
        {
            if (Failures.IsDisabled(ext))
            {
                continue;
            }

            string callback = nameof(IActivityExtension.AppliesTo);
            try
            {
                bool applies = ext.AppliesTo(activity);
                Failures.RecordSuccess(ext, callback);
                if (!applies)
                {
                    continue;
                }

                arguments ??= ReadArguments(asr);
                var ctx = new ExtensionExecutionContext(asr.Activity, asr.State, asr.InstanceId, activity, ext, arguments);
                if (isBefore)
                {
                    callback = nameof(IActivityExtension.OnBeforeExecute);
                    ext.OnBeforeExecute(ctx);
                }
                else
                {
                    callback = nameof(IActivityExtension.OnAfterExecute);
                    ext.OnAfterExecute(ctx);
                }

                Failures.RecordSuccess(ext, callback);
            }
            catch (Exception ex)
            {
                Failures.RecordFailure(ext, callback, asr.Activity.Name, ex);
            }
        }
    }

    private IReadOnlyDictionary<string, object?> ReadArguments(ActivityStateRecord asr)
    {
        if (!_captureArguments)
        {
            return EmptyArguments;
        }

        try
        {
            var dict = new Dictionary<string, object?>();
            foreach (var kvp in asr.Arguments)
            {
                dict[kvp.Key] = kvp.Value;
            }
            return dict;
        }
        catch (Exception ex)
        {
            Failures.RecordDispatcherFailure("argument capture", ex);
            return EmptyArguments;
        }
    }

    private Dictionary<string, Activity> EnsureMap()
    {
        if (_byId is not null)
        {
            return _byId;
        }

        lock (_gate)
        {
            if (_byId is null)
            {
                var map = new Dictionary<string, Activity>(StringComparer.Ordinal);
                BuildMap(_root, map, new HashSet<Activity>());
                _byId = map;
            }
        }
        return _byId;
    }

    private void BuildMap(Activity activity, Dictionary<string, Activity> map, HashSet<Activity> visited)
    {
        if (activity is null || !visited.Add(activity))
        {
            return;
        }

        if (!string.IsNullOrEmpty(activity.Id))
        {
            map[activity.Id] = activity;
        }

        List<Activity> children;
        try
        {
            children = _getChildren(activity).ToList();
        }
        catch (Exception ex)
        {
            // Skip this subtree only: activities mapped elsewhere still dispatch, and the map is built
            // once, so the failure is not repeated on every record.
            Failures.RecordDispatcherFailure($"activity map ('{activity.DisplayName}')", ex);
            return;
        }

        foreach (var child in children)
        {
            BuildMap(child, map, visited);
        }
    }

    private static TrackingProfile BuildCaptureProfile()
    {
        var query = new ActivityStateQuery { ActivityName = "*" };
        query.States.Add("*");
        query.Arguments.Add("*");
        query.Variables.Add("*");
        return new TrackingProfile { Queries = { query } };
    }
}
