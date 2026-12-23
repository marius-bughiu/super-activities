using System.Activities.Tracking;
using System.Diagnostics;
using Definition = Super.Extensions.ExtensionDispatchTrackingParticipant.Definition;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.Extensions;

/// <summary>
/// One run as a tree of activity spans below a job span, built from serial tracking records.
/// A span leaves only when its nearest exported ancestor is known, so no span names a missing parent.
/// </summary>
internal sealed class SpanTree
{
    // The same bound as activity start times. Children of an instance beyond it belong to the job.
    internal const int MaxOpen = 4096;
    // The semantic conventions' value for a failure without a known exception class.
    internal const string OtherError = "_OTHER";

    /// <summary>One activity instance. Holds its definition and filtered text, never live values.</summary>
    internal sealed class Node(string? instance, Definition? definition, Node? parent)
    {
        private string? _spanId;

        internal string? Instance { get; set; } = instance;
        internal Definition? Definition { get; } = definition;
        internal Node? Parent { get; } = parent;
        internal DateTime? Start { get; set; }
        internal bool Closed { get; set; }
        /// <summary>
        /// Ended without running and has no span. This changes if one of its inputs failed,
        /// or if the span of an input that was evaluated names it as the parent.
        /// </summary>
        internal bool Skipped { get; set; }
        /// <summary>Absent while the activity runs and for an activity that no sink will see.</summary>
        internal Ending? End { get; set; }
        /// <summary>Part of the exported trace. The volume policy chose it or an exported child names it.</summary>
        internal bool Kept { get; set; }
        /// <summary>A span that already left names it, so it has to follow under any later settings.</summary>
        internal bool Named { get; set; }
        internal FaultStage Stage { get; set; }
        /// <summary>Absent if a rule or new settings hide the details, whatever the stage.</summary>
        internal SpanFault? Fault { get; set; }
        internal string? ErrorType { get; set; }
        /// <summary>Failed children that are not decided yet.</summary>
        internal HashSet<Node>? Waiting { get; set; }
        internal string SpanId => _spanId ??= NewSpanId();
    }

    /// <summary>Which of the two fault records of an activity arrived.</summary>
    internal enum FaultStage { None, Raised, Decided }

    /// <summary>
    /// The filtered content of a terminal record, or the last known state without one.
    /// An absent name takes the text that the current settings allow when the span leaves.
    /// </summary>
    internal sealed record Ending(DateTime Time, string State, string? Name = null, string? Milestone = null,
        IReadOnlyDictionary<string, object?>? Arguments = null, bool NeverRan = false);

    private readonly Func<string, Definition?> _define;
    private readonly Func<Definition, bool> _mayExport;
    private readonly Func<Definition, (string Name, string? Milestone)> _label;
    private readonly Action<SpanRecord> _send;
    private readonly Dictionary<string, Node> _open = new(StringComparer.Ordinal);
    // Faulted activities still waiting for their fault record or for a handler's decision. No more than MaxOpen.
    private readonly Dictionary<string, Node> _undecided = new(StringComparer.Ordinal);
    // Complete spans of the trace, which leave with the next commit.
    private readonly List<Node> _ready = new();
    private readonly string _jobSpan = NewSpanId();
    private RunContext? _origin;
    private string? _unhandled;
    private bool _warned;

    /// <param name="define">Looks up an activity definition by ID.</param>
    /// <param name="mayExport">Whether the rules and filters could keep a span that is still open.</param>
    /// <param name="label">Filters the name and the milestone of an activity with the current settings.</param>
    /// <param name="send">Receives each finished span once.</param>
    internal SpanTree(Func<string, Definition?> define, Func<Definition, bool> mayExport,
        Func<Definition, (string Name, string? Milestone)> label, Action<SpanRecord> send)
    {
        _define = define;
        _mayExport = mayExport;
        _label = label;
        _send = send;
    }

    internal int OpenCount => _open.Count;
    internal int UndecidedCount => _undecided.Count;
    internal Node[] Open() => _open.Values.ToArray();

    private static string NewSpanId() => ActivitySpanId.CreateRandom().ToHexString();
    private static string Placeholder(string definition) => "~" + definition;

    internal void Schedule(ActivityInfo? parent, ActivityInfo child) =>
        Add(child.InstanceId, child.Id, parent == null ? null : Find(parent));

    /// <summary>Find or add an instance. Its first record also starts the ancestors that have none yet.</summary>
    internal Node? Observe(ActivityInfo activity, DateTime time)
    {
        var found = Find(activity);
        // Argument expressions run before the activity that owns them. An activity can also end without
        // running or outlive the host that saw it start. Its span still encloses its children.
        for (var node = found; node is { Start: null }; node = node.Parent) node.Start = time;
        return found;
    }

    // A reload, a late binding or a profile without hierarchy events hides the schedule record.
    // The definition still names the parent, exactly unless several of its instances are open.
    private Node? Find(ActivityInfo activity)
    {
        if (_open.TryGetValue(activity.InstanceId, out var node)) return node;
        if (_open.Remove(Placeholder(activity.Id), out node))
        {
            node.Instance = activity.InstanceId;
            return _open[activity.InstanceId] = node;
        }
        return Add(activity.InstanceId, activity.Id, Infer(_define(activity.Id)?.ParentId));
    }

    private Node? Infer(string? definition)
    {
        if (definition == null) return null;
        foreach (var node in _open.Values)
            if (node.Definition?.Activity.Id == definition) return node;
        return Add(null, definition, Infer(_define(definition)?.ParentId));
    }

    private Node? Add(string? instance, string definition, Node? parent)
    {
        if (_open.Count < MaxOpen)
            return _open[instance ?? Placeholder(definition)] = new Node(instance, _define(definition), parent);
        if (!_warned)
        {
            _warned = true;
            RunHealth.Warn("SUPER-D010", $"Super reached {MaxOpen} open spans. New activities have no span " +
                "until a slot is available. Their children appear under the job.", TraceEventType.Warning);
        }
        return null;
    }

    /// <summary>Stop following an instance without a span of its own.</summary>
    internal void Forget(string instance) => _open.Remove(instance);

    /// <summary>
    /// End an activity. A null ending hides it, and its children move to the next exported ancestor.
    /// Set <paramref name="awaitFault"/> if a faulted activity's own fault record is still to come.
    /// </summary>
    internal void Close(Node node, Ending? ending, bool awaitFault)
    {
        _open.Remove(node.Instance ?? Placeholder(node.Definition!.Value.Activity.Id));
        node.Closed = true;
        node.End = ending;

        // A child that failed without a fault record was stopped by its host or by Terminate Workflow.
        if (node.Waiting is { } children)
            foreach (var child in children)
                if (child.Stage == FaultStage.None) Settle(child.Instance!);
        if (ending?.State == ActivityStates.Faulted)
        {
            // After an unhandled fault the runtime also faults the ancestors, without records of their own.
            if (_unhandled != null) node.ErrorType = _unhandled;
            else if (awaitFault && node.Stage != FaultStage.Decided && Wait(node)) return;
        }
        Finish(node);
    }

    private bool Wait(Node node)
    {
        // A scope can handle any number of failed inputs, and without fault records none is ever decided.
        // The record that shows an unhandled one follows at once, so the earlier ones were handled.
        if (_undecided.Count >= MaxOpen)
            foreach (var (instance, earlier) in _undecided)
                if (earlier.Stage == FaultStage.None) Settle(instance);
        if (_undecided.Count >= MaxOpen) return false;
        _undecided[node.Instance!] = node;
        if (node.Parent is { } parent) (parent.Waiting ??= []).Add(node);
        return true;
    }

    private void Settle(string instance)
    {
        if (!_undecided.Remove(instance, out var node)) return;
        node.Parent?.Waiting?.Remove(node);
        Finish(node);
    }

    private void Finish(Node node)
    {
        if (node.Skipped) node.Kept = false;
        else if (node.Kept && node.End != null) _ready.Add(node);
    }

    /// <summary>Put a closed activity in the trace, or promise to when it closes.</summary>
    internal void Keep(Node node)
    {
        if (node.Kept) return;
        bool finished = node.End != null && !(node.Instance is { } instance && _undecided.ContainsKey(instance));
        // The volume policy can choose a failed activity before the end shows that its host stopped it.
        if (finished && node.Skipped) return;
        node.Kept = true;
        if (finished) _ready.Add(node);
    }

    /// <summary>A fault starts or passes another handler. A null fault comes from a source that rules hide.</summary>
    internal void FaultRaised(string source, SpanFault? fault)
    {
        if (FaultSource(source) is { } node)
        {
            node.Fault ??= fault;
            node.Skipped = false;
            if (node.Stage == FaultStage.None) node.Stage = FaultStage.Raised;
        }
        // Rethrow fails with its own state record, but the runtime reports the original source again.
        foreach (var (instance, other) in _undecided)
        {
            if (other.Stage != FaultStage.None || instance == source) continue;
            other.ErrorType = fault?.Type;
            Settle(instance);
        }
    }

    internal void FaultDecided(string source, bool handled, SpanFault? fault)
    {
        if (!handled) _unhandled ??= fault?.Type ?? OtherError;
        if (FaultSource(source) is { } node)
        {
            node.Fault = fault;
            node.Stage = FaultStage.Decided;
        }
        Settle(source);
    }

    // The source has usually closed by now. Its record can also follow the fault's cleanup.
    private Node? FaultSource(string instance) =>
        _undecided.GetValueOrDefault(instance) ?? _open.GetValueOrDefault(instance);

    /// <summary>
    /// Send the kept spans that are complete. Without <paramref name="force"/>, a faulted
    /// activity waits until a handler has decided.
    /// </summary>
    internal void Commit(RunContext run, bool force = false)
    {
        if (force)
            foreach (var (instance, node) in _undecided)
                if (node.Kept || node.Skipped) Settle(instance);
        // Naming a parent that never ran adds its span to the list.
        for (int i = 0; i < _ready.Count; i++) _send(Describe(_ready[i], run));
        _ready.Clear();
    }

    private string ParentId(Node node)
    {
        for (var parent = node.Parent; parent != null; parent = parent.Parent)
        {
            // An open ancestor has no volume decision yet, and one that never ran gets none. Naming it here
            // commits to sending it, outside sampling and limits. Open activities and sent children bound
            // the number of these spans.
            if (!parent.Kept && (parent.Closed && !parent.Skipped ||
                parent.Definition is not { } definition || !_mayExport(definition))) continue;
            parent.Skipped = false;
            parent.Named = true;
            Keep(parent);
            return parent.SpanId;
        }
        return _jobSpan;
    }

    private SpanRecord Describe(Node node, RunContext run)
    {
        var activity = node.Definition!.Value.Activity;
        var ending = node.End!;
        var (label, milestone) = ending.Name == null ? _label(node.Definition.Value) : (ending.Name, ending.Milestone);
        var type = activity.GetType();
        string typeName = type.FullName ?? type.Name, shortName = ActivityIdentity.ShortName(typeName);
        var attributes = new List<KeyValuePair<string, object>>(8)
        {
            new(Names.ActivityType, shortName),
            new(Names.ActivityClrType, typeName),
            new(Names.ActivityId, activity.Id),
            new(Names.ActivityState, ending.State),
        };
        if (node.Instance != null) attributes.Add(new(Names.ActivityInstanceId, node.Instance));
        if (ending.NeverRan) attributes.Add(new(Names.ActivityStarted, false));
        if (milestone != null) attributes.Add(new(Names.Milestone, milestone));
        if (node.Fault is { } fault)
        {
            attributes.Add(new(Names.FaultKind, fault.Kind.ToString()));
            if (fault.Handled is { } handled) attributes.Add(new(Names.FaultHandled, handled));
        }
        bool failed = ending.State == ActivityStates.Faulted;
        if (failed) attributes.Add(new(Names.ErrorType, node.Fault?.Type ?? node.ErrorType ?? OtherError));
        var start = node.Start!.Value;
        // Trace backends reject or mislabel a span without a name.
        var name = string.IsNullOrWhiteSpace(label) ? shortName : label;
        return new(run, node.SpanId, ParentId(node), name, start, Later(start, ending.Time))
        {
            Origin = _origin ??= run,
            Failed = failed,
            Fault = node.Fault,
            Attributes = attributes,
            Arguments = ending.Arguments,
        };
    }

    /// <summary>
    /// The root of the trace. An absent outcome means that no terminal workflow record arrived. An exception
    /// can reach the host without fault records, so the dispatcher passes that fact on its own.
    /// </summary>
    internal SpanRecord Job(RunContext run, string name, DateTime start, DateTime end, RunOutcome? outcome, bool unhandled)
    {
        var attributes = new List<KeyValuePair<string, object>>(4)
        {
            new(Names.WorkflowInstanceId, run.WorkflowInstanceId.ToString("D")),
        };
        // Directories can name accounts and customers. A filtered path no longer has a usable file name.
        if (run is { WorkflowFileUnchanged: true, WorkflowFilePath: { } path } &&
            path[(path.LastIndexOfAny(['/', '\\']) + 1)..] is { Length: > 0 } file)
            attributes.Add(new(Names.WorkflowFile, file));
        if (outcome != null) attributes.Add(new(Names.RunOutcome, outcome.Value.ToString()));
        bool stopped = outcome is RunOutcome.Faulted or RunOutcome.Terminated or RunOutcome.Aborted;
        // The host can cancel a run after an unhandled fault. The job still failed.
        bool failed = stopped || unhandled || _unhandled != null;
        if (failed) attributes.Add(new(Names.ErrorType, _unhandled ?? (stopped ? outcome!.Value : RunOutcome.Faulted).ToString()));
        return new(run, _jobSpan, null, name, start, Later(start, end))
        {
            Origin = _origin ??= run,
            IsJob = true,
            Failed = failed,
            Attributes = attributes,
        };
    }

    // The wall clock can go backwards during a run.
    private static DateTime Later(DateTime start, DateTime end) => end < start ? start : end;

    /// <summary>
    /// Drop everything filtered under an earlier policy. Open activities hold no text yet, so they stay unless
    /// a pause hides their terminal records. A parent that a sent span names has to follow in any case.
    /// </summary>
    internal void Reset(bool paused)
    {
        // When such a parent leaves, it can name any of its own ancestors.
        var needed = new HashSet<Node>();
        foreach (var node in _ready.Concat(_undecided.Values).Concat(_open.Values))
            for (var item = node.Named ? node : null; item != null && needed.Add(item); item = item.Parent)
            {
                item.Fault = null;
                item.ErrorType = null;
                if (item.End is { } end) item.End = new(end.Time, end.State, NeverRan: end.NeverRan);
            }

        _ready.RemoveAll(node => !needed.Contains(node));
        foreach (var (instance, node) in _undecided)
        {
            if (needed.Contains(node)) continue;
            _undecided.Remove(instance);
            node.Parent?.Waiting?.Remove(node);
        }
        foreach (var (key, node) in _open)
        {
            node.Fault = null;
            if (paused && !needed.Contains(node)) _open.Remove(key);
        }
    }
}
