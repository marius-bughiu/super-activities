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
    // The default link limit of the OpenTelemetry SDKs.
    internal const int MaxLinks = 128;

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
        /// <summary>Producers of the queue items that this activity processes. Makes it a consumer span.</summary>
        internal List<SpanLink>? Links { get; set; }
        /// <summary>What the workflow added to this span.</summary>
        internal SpanDetails? Details { get; set; }
        /// <summary>The workflow asked for this span, so steps inside can change it.</summary>
        internal bool IsExplicit => Links != null || Definition?.Activity is ISpanScope;
        /// <summary>
        /// The last fault inside an explicit span that no handler inside has taken yet. The runtime reports
        /// Canceled for an activity that a handler further out stopped.
        /// </summary>
        internal (string Source, string? Type)? Escaping { get; set; }
        internal string SpanId => _spanId ??= NewSpanId();
    }

    /// <summary>Which of the two fault records of an activity arrived.</summary>
    internal enum FaultStage { None, Raised, Decided }

    /// <summary>
    /// The filtered content of a terminal record, or the last known state without one.
    /// An absent name takes the text that the current settings allow when the span leaves.
    /// Secrets is the number of credentials that the filter knew.
    /// </summary>
    internal sealed record Ending(DateTime Time, string State, string? Name = null, string? Milestone = null,
        IReadOnlyDictionary<string, object?>? Arguments = null, bool NeverRan = false, int Secrets = 0);

    /// <summary>
    /// An activity that was open when the job was suspended. The next part gets no record that names its parent.
    /// </summary>
    /// <param name="Activity">ID of its definition.</param>
    /// <param name="Parent">Instance ID of the activity around it. Absent for the root and if it is unknown.</param>
    /// <param name="Name">
    /// Name that the workflow asked for. One that a rule changed is withheld, because the next part can know
    /// other credentials and only finds them in a whole text.
    /// </param>
    /// <param name="Kind">Kind that the workflow asked for.</param>
    internal sealed record Suspended(string Activity, string? Parent, string? Name = null, SpanKind Kind = SpanKind.Internal);

    private readonly Func<string, Definition?> _define;
    private readonly Func<Definition, bool> _mayExport;
    private readonly Func<Definition, (string Name, string? Milestone)> _label;
    private readonly Action<SpanRecord> _send;
    private readonly Func<int> _secrets;
    private readonly Func<string, string> _scrub;
    private readonly Dictionary<string, Node> _open = new(StringComparer.Ordinal);
    // Open activities of the part before this one, by instance, until a record leads to them.
    private Dictionary<string, Suspended> _suspended = new(StringComparer.Ordinal);
    private int _resumedSecrets;
    // Faulted activities still waiting for their fault record or for a handler's decision. No more than MaxOpen.
    private readonly Dictionary<string, Node> _undecided = new(StringComparer.Ordinal);
    // Complete spans of the trace, which leave with the next commit.
    private readonly List<Node> _ready = new();
    private readonly List<SpanLink> _jobLinks = new();
    // What running activities asked for, by instance. The record of the activity follows later.
    private readonly Dictionary<string, SpanRequest> _requests = new(StringComparer.Ordinal);
    private SpanDetails? _job;
    private RunContext? _origin;
    private string? _unhandled;
    private bool _warned, _explicit, _linksFull, _detailsFull;

    /// <param name="define">Looks up an activity definition by ID.</param>
    /// <param name="mayExport">Whether the rules and filters could keep a span that is still open.</param>
    /// <param name="label">Filters the name and the milestone of an activity with the current settings.</param>
    /// <param name="send">Receives each finished span once.</param>
    /// <param name="secrets">How many credentials the run knows now.</param>
    /// <param name="scrub">Withholds a text that contains one of them.</param>
    internal SpanTree(Func<string, Definition?> define, Func<Definition, bool> mayExport,
        Func<Definition, (string Name, string? Milestone)> label, Action<SpanRecord> send,
        Func<int>? secrets = null, Func<string, string>? scrub = null)
    {
        _define = define;
        _mayExport = mayExport;
        _label = label;
        _send = send;
        _secrets = secrets ?? (static () => 0);
        _scrub = scrub ?? (static text => text);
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

    // A late binding, a profile without hierarchy events or a reload of an older state hides the schedule record.
    // The definition still names the parent, exactly unless several of its instances are open.
    private Node? Find(ActivityInfo activity) =>
        _open.TryGetValue(activity.InstanceId, out var node) ? node : Open(activity.InstanceId, activity.Id);

    private Node? Open(string instance, string activity)
    {
        // Removing the entry first also ends the search in a damaged state that names an activity as its own parent.
        if (_suspended.Remove(instance, out var saved) && saved.Activity != activity) saved = null;
        if (_open.Remove(Placeholder(activity), out var node))
        {
            node.Instance = instance;
            _open[instance] = node;
        }
        else node = Add(instance, activity, Continue(saved?.Parent) ?? Infer(_define(activity)?.ParentId));
        if (node != null && saved is { Name: not null } or { Kind: not SpanKind.Internal })
            Add(node.Details ??= new(), new(saved.Name, saved.Kind, []) { Secrets = _resumedSecrets });
        return node;
    }

    private Node? Continue(string? instance)
    {
        if (instance == null) return null;
        if (_open.TryGetValue(instance, out var node)) return node;
        return _suspended.TryGetValue(instance, out var saved) && _define(saved.Activity) != null ? Open(instance, saved.Activity) : null;
    }

    /// <summary>The open activities, for the next part of a suspended job.</summary>
    internal Dictionary<string, Suspended> Suspend()
    {
        // Those that did nothing in this part are still open. The part can have learned a credential since they were read.
        var open = _suspended.ToDictionary(static item => item.Key,
            item => item.Value is { Name: { } name } saved ? saved with { Name = _scrub(name) } : item.Value, StringComparer.Ordinal);
        foreach (var node in _open.Values)
        {
            if (node is not { Instance: { } instance, Definition: { } definition }) continue;
            var details = definition.Activity is ISpanScope ? Details(node) : null;
            open[instance] = new(definition.Id, node.Parent?.Instance,
                details is { HasChangedName: true } ? ValueRedaction.RedactedValue : details?.Name, details?.Kind ?? SpanKind.Internal);
        }
        return open;
    }

    /// <summary>Continue the open activities of the part before. The first call wins, because the job can have gone on since.</summary>
    /// <param name="open">What <see cref="Suspend"/> returned, with names that the current filter allows.</param>
    /// <param name="secrets">How many credentials that filter knew.</param>
    internal void Resume(Dictionary<string, Suspended> open, int secrets = 0)
    {
        if (_suspended.Count != 0 || _open.Count != 0) return;
        _suspended = open;
        _resumedSecrets = secrets;
    }

    private Node? Infer(string? definition)
    {
        if (definition == null) return null;
        foreach (var node in _open.Values)
            if (node.Definition?.Id == definition) return node;
        return Add(null, definition, Infer(_define(definition)?.ParentId));
    }

    private Node? Add(string? instance, string definition, Node? parent)
    {
        if (_open.Count < MaxOpen)
        {
            var node = new Node(instance, _define(definition), parent);
            _explicit |= node.IsExplicit;
            return _open[instance ?? Placeholder(definition)] = node;
        }
        if (!_warned)
        {
            _warned = true;
            RunHealth.Warn("SUPER-D010", $"Super reached {MaxOpen} open spans. New activities have no span " +
                "until a slot is available. Their children appear under the job.", TraceEventType.Warning);
        }
        return null;
    }

    /// <summary>Stop following an instance without a span of its own.</summary>
    internal void Forget(string instance)
    {
        _open.Remove(instance);
        _requests.Remove(instance);
        _suspended.Remove(instance);
    }

    /// <summary>
    /// End an activity. A null ending hides it, and its children move to the next exported ancestor.
    /// Set <paramref name="awaitFault"/> if a faulted activity's own fault record is still to come, and
    /// <paramref name="faulted"/> if a hidden one failed.
    /// </summary>
    internal void Close(Node node, Ending? ending, bool awaitFault, bool faulted = false)
    {
        _open.Remove(node.Instance ?? Placeholder(node.Definition!.Value.Id));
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
        // The fault record leads from a hidden activity to the explicit span that failed because of it.
        else if (faulted && awaitFault && node.Stage == FaultStage.None && InExplicit(node) && Wait(node)) return;
        Finish(node);
    }

    /// <summary>A fault went through this open span, which the workflow asked for, and no handler inside took it.</summary>
    internal bool LeftByFault(string instance) => _open.TryGetValue(instance, out var node) && node.Escaping != null;

    private bool InExplicit(Node node)
    {
        for (var item = _explicit ? node.Parent : null; item != null; item = item.Parent)
            if (item is { IsExplicit: true, Closed: false }) return true;
        return false;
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

    /// <summary>
    /// Connect the activity around <paramref name="node"/> to the producer of its queue item. This is an explicit
    /// request, so only <paramref name="shown"/> can prevent the span and not the volume policy. Without
    /// a visible container the job gets the link.
    /// </summary>
    internal void Link(Node? node, SpanLink link, Func<Definition, bool> shown)
    {
        var owner = node?.Parent;
        while (owner != null && (owner.Definition is not { } definition || !shown(definition))) owner = owner.Parent;
        var links = owner == null ? _jobLinks : owner.Links ??= new();
        if (IsFull(links)) return;
        links.Add(link);
        if (owner == null) return;
        _explicit = true;
        Keep(owner);
    }

    /// <summary>
    /// The current span for the steps in <paramref name="node"/>: the innermost one that the workflow asked for, or
    /// null for the job. The volume policy can leave out any other activity, so those never count.
    /// </summary>
    internal static Node? Current(Node? node, Func<Definition, bool> shown)
    {
        while (node != null && !(node is { IsExplicit: true, Definition: { } definition } && shown(definition))) node = node.Parent;
        return node;
    }

    /// <summary>
    /// ID of the innermost span around <paramref name="node"/>, or its own, that sampling cannot leave out. Null for the
    /// job. As in <see cref="ParentId"/>, a record that leaves with this ID commits to sending the span outside the limits.
    /// </summary>
    internal string? CommitTo(Node? node, Func<Definition, bool> shown)
    {
        while (node is { Kept: false } && !(node is { IsExplicit: true, Closed: false, Definition: { } definition } && shown(definition))) node = node.Parent;
        if (node == null) return null;
        node.Named = true;
        Keep(node);
        return node.SpanId;
    }

    /// <summary>The run as the trace describes it from now on.</summary>
    internal RunContext Describe(RunContext run) => _origin ??= run;

    /// <summary>Remember what the running activity <paramref name="instance"/> asked for.</summary>
    internal void Request(string instance, SpanRequest request)
    {
        // Records arrive soon. Only instances that the tracked definition does not have can stay here.
        if (_requests.Count < MaxOpen) _requests[instance] = request;
    }

    /// <summary>A step ended. Change the span that it asked for.</summary>
    internal void Apply(string instance, Node? step, Func<Definition, bool> shown)
    {
        if (!_requests.Remove(instance, out var request)) return;
        var owner = request.OnRoot ? null : Current(step?.Parent, shown);
        if (owner == null) Add(_job ??= new(), request);
        else
        {
            // Its own request comes first, so that a step inside can replace a value.
            Details(owner);
            Add(owner.Details ??= new(), request);
        }
    }

    /// <summary>
    /// An activity with a span of its own ended. Rules can hide the span, and a full tree has none, but a request
    /// that nobody takes would use up the room for later ones.
    /// </summary>
    internal void Take(string instance, Node? node)
    {
        if (node == null) _requests.Remove(instance);
        else Details(node);
    }

    /// <summary>What the workflow added to the span of this activity so far.</summary>
    internal SpanDetails? Details(Node node)
    {
        if (node.Instance is { } instance && _requests.Remove(instance, out var own)) Add(node.Details ??= new(), own);
        return Checked(node.Details);
    }

    // The text of an open span can wait here for hours. The workflow can learn a credential in the meantime.
    private SpanDetails? Checked(SpanDetails? details)
    {
        details?.Protect(_secrets(), _scrub);
        return details;
    }

    private void Add(SpanDetails details, SpanRequest request)
    {
        // The new text has seen more credentials than the earlier one.
        Checked(details);
        // The fault record arrives before the one of the step that recorded the exception.
        if (request is { Origin.Restricted: true, Event: { Exception: { } fault } item })
            request = request with { Event = item with { Exception = fault with { Message = null } } };
        if (details.Add(request) || _detailsFull) return;
        _detailsFull = true;
        RunHealth.Warn(CustomSpans.DiagnosticCode, $"A span has room for {SpanDetails.MaxAttributes} attributes, " +
            $"{SpanDetails.MaxEvents} events and {SpanDetails.MaxCharacters} characters from the workflow. Super ignores the rest.");
    }

    private bool IsFull(List<SpanLink> links)
    {
        if (links.Count < MaxLinks) return false;
        if (!_linksFull)
            RunHealth.Warn(TraceContextSource.DiagnosticCode, $"A span has {MaxLinks} links. Super ignores further ones.");
        return _linksFull = true;
    }

    private void Escape(Node node, string source, string? type)
    {
        if (!_explicit) return;
        for (var item = node.Parent; item != null; item = item.Parent)
            if (item is { IsExplicit: true, Closed: false }) item.Escaping = (source, type);
    }

    /// <summary>A fault starts or passes another handler. A null fault comes from a source that rules hide.</summary>
    internal void FaultRaised(string source, SpanFault? fault)
    {
        if (FaultSource(source) is { } node)
        {
            node.Fault ??= fault;
            node.Skipped = false;
            if (node.Stage == FaultStage.None) node.Stage = FaultStage.Raised;
            Escape(node, source, fault?.Type);
        }
        // Rethrow fails with its own state record, but the runtime reports the original source again.
        foreach (var (instance, other) in _undecided)
        {
            if (other.Stage != FaultStage.None || instance == source) continue;
            other.ErrorType = fault?.Type;
            Escape(other, source, fault?.Type);
            Settle(instance);
        }
    }

    internal void FaultDecided(string source, bool handled, SpanFault? fault)
    {
        if (!handled) _unhandled ??= fault?.Type ?? OtherError;
        // An explicit span that is still open contains the handler.
        else if (_explicit)
            foreach (var open in _open.Values)
                if (open.Escaping?.Source == source) open.Escaping = null;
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

    private string ParentId(Node node, RunContext run)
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
        return run.Trace.SpanId;
    }

    private SpanRecord Describe(Node node, RunContext run)
    {
        var activity = node.Definition!.Value.Activity;
        var ending = node.End!;
        // By default a span waits for the end of the run. The workflow can have learned a credential since.
        if (ending.Name is { } known && ending.Secrets != _secrets())
        {
            ending = ending with
            {
                Name = _scrub(known), Milestone = ending.Milestone is { } point ? _scrub(point) : null,
                Arguments = ending.Arguments?.Where(pair => _scrub(pair.Key) == pair.Key)
                    .ToDictionary(static pair => pair.Key, pair => pair.Value is string text ? _scrub(text) : pair.Value)
            };
            if (node.Fault is { Message: { } message } raised) node.Fault = raised with { Message = _scrub(message) };
        }
        var (label, milestone) = ending.Name == null ? _label(node.Definition.Value) : (ending.Name, ending.Milestone);
        var type = activity.GetType();
        string typeName = type.FullName ?? type.Name, shortName = ActivityIdentity.ShortName(typeName);
        var attributes = new List<KeyValuePair<string, object>>(8)
        {
            new(Names.ActivityType, shortName),
            new(Names.ActivityClrType, typeName),
            new(Names.ActivityId, node.Definition.Value.Id),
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
        var details = Details(node);
        bool failed = ending.State == ActivityStates.Faulted ||
            ending.State == ActivityStates.Canceled && node.Escaping != null;
        var error = failed ? node.Fault?.Type ?? node.ErrorType ?? node.Escaping?.Type ?? OtherError : details?.ErrorType;
        if (error != null) attributes.Add(new(Names.ErrorType, error));
        var start = node.Start!.Value;
        // Trace backends reject or mislabel a span without a name.
        var name = string.IsNullOrWhiteSpace(label) ? shortName : label;
        if (node.Links != null) name = Consumer(node.Links, attributes);
        name = details?.Name ?? name;
        AddOwn(attributes, details);
        run.Trace.Use();
        return new(run, node.SpanId, ParentId(node, run), name, start, Later(start, ending.Time))
        {
            Origin = Describe(run),
            Links = node.Links?.ToArray() ?? [],
            IsConsumer = node.Links != null,
            Kind = node.Links != null ? SpanKind.Consumer : details?.Kind ?? SpanKind.Internal,
            Events = details?.Events ?? [],
            Failed = error != null,
            Fault = node.Fault,
            Attributes = attributes,
            Arguments = ending.Arguments,
        };
    }

    // Super's own fields win. A repeated key would make the span invalid.
    private static void AddOwn(List<KeyValuePair<string, object>> attributes, SpanDetails? details)
    {
        if (details == null) return;
        int fixedCount = attributes.Count;
        foreach (var pair in details.Attributes)
            if (attributes.FindIndex(0, fixedCount, existing => existing.Key == pair.Key) < 0) attributes.Add(pair);
    }

    // The process span of the messaging conventions, named after the operation and the queue.
    private static string Consumer(List<SpanLink> links, List<KeyValuePair<string, object>> attributes)
    {
        const string process = "process";
        attributes.Add(new(Names.MessagingSystemName, "uipath_orchestrator"));
        attributes.Add(new(Names.MessagingOperationName, process));
        attributes.Add(new(Names.MessagingOperationType, process));
        if (links is [{ MessageId: { } id }])
        {
            attributes.Add(new(Names.MessagingMessageId, id));
            links[0] = links[0] with { MessageId = null };
        }
        var queue = links[0].Destination;
        if (queue == null || links.Any(link => link.Destination != queue)) return process;
        attributes.Add(new(Names.MessagingDestinationName, queue));
        return process + " " + queue;
    }

    /// <summary>
    /// The root of the job's spans, below the caller's span if there is one. An absent outcome means that no
    /// terminal workflow record arrived. An exception can reach the host without fault records, so the
    /// dispatcher passes that fact on its own. A job that was suspended has one such span for each segment.
    /// </summary>
    internal SpanRecord Job(RunContext run, string name, DateTime start, DateTime end, RunOutcome? outcome, bool unhandled,
        bool suspended = false)
    {
        var attributes = new List<KeyValuePair<string, object>>(4)
        {
            new(Names.WorkflowInstanceId, run.WorkflowInstanceId.ToString("D")),
        };
        if (run.WorkflowFileName is { } file) attributes.Add(new(Names.WorkflowFile, file));
        if (outcome != null) attributes.Add(new(Names.RunOutcome, outcome.Value.ToString()));
        bool stopped = outcome is RunOutcome.Faulted or RunOutcome.Terminated or RunOutcome.Aborted;
        // The host can cancel a run after an unhandled fault. The job still failed.
        bool failed = stopped || unhandled || _unhandled != null;
        var own = Checked(_job);
        var error = failed ? _unhandled ?? (stopped ? outcome!.Value : RunOutcome.Faulted).ToString() : own?.ErrorType;
        if (error != null) attributes.Add(new(Names.ErrorType, error));
        var trace = run.Trace.Use();
        if (suspended || trace.Segment > 1) attributes.Add(new(Names.RunSegment, trace.Segment));
        if (suspended) attributes.Add(new(Names.RunSuspended, true));
        // The trace had already started when this caller became known.
        if (trace.Late is { } late) PutFirst(late);
        if (trace.Previous is { } previous) PutFirst(previous);
        if (run.Policy is { } policy)
        {
            attributes.Add(new(Names.PolicyId, policy.Id));
            attributes.Add(new(Names.PolicyVersion, policy.Version));
            attributes.Add(new(Names.PolicySha256, policy.Sha256));
        }
        AddOwn(attributes, own);
        return new(run, trace.SpanId, trace.Parent?.SpanId, name, start, Later(start, end))
        {
            Origin = Describe(run),
            Links = _jobLinks.ToArray(),
            IsJob = true,
            Kind = SpanKind.Server,
            Events = own?.Events ?? [],
            Failed = error != null,
            Attributes = attributes,
        };
    }

    // These links matter more than the last queue item.
    private void PutFirst(TraceContext context)
    {
        if (IsFull(_jobLinks)) _jobLinks.RemoveAt(_jobLinks.Count - 1);
        _jobLinks.Insert(0, new(context));
    }

    // The wall clock can go backwards during a run.
    private static DateTime Later(DateTime start, DateTime end) => end < start ? start : end;

    /// <summary>
    /// Drop everything filtered under an earlier policy. Open activities hold no text yet, so they stay unless
    /// a pause hides their terminal records. A parent that a sent span names has to follow in any case.
    /// </summary>
    internal void Reset(bool paused)
    {
        Forget(_jobLinks);
        _requests.Clear();
        _job = null;
        _suspended = paused ? new(StringComparer.Ordinal) : _suspended.ToDictionary(static item => item.Key,
            static item => new Suspended(item.Value.Activity, item.Value.Parent), StringComparer.Ordinal);
        // When such a parent leaves, it can name any of its own ancestors.
        var needed = new HashSet<Node>();
        foreach (var node in _ready.Concat(_undecided.Values).Concat(_open.Values))
            for (var item = node.Named ? node : null; item != null && needed.Add(item); item = item.Parent)
            {
                item.Fault = null;
                item.ErrorType = null;
                item.Details = null;
                item.Escaping = item.Escaping is { } fault ? (fault.Source, null) : null;
                Forget(item.Links);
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
            node.Details = null;
            node.Escaping = node.Escaping is { } fault ? (fault.Source, null) : null;
            Forget(node.Links);
            if (paused && !needed.Contains(node)) _open.Remove(key);
        }
    }

    private static void Forget(List<SpanLink>? links)
    {
        for (int i = 0; i < links?.Count; i++) links[i] = new(links[i].Context);
    }
}
