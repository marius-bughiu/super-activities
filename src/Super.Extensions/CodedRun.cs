using System.Activities;
using System.Activities.Tracking;
using System.Globalization;
using System.Security;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using Definition = Super.Extensions.ExtensionDispatchTrackingParticipant.Definition;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions;

/// <summary>
/// One run of C# code, reported to the extensions like one workflow instance. Create it with
/// <see cref="SuperCode.Begin"/>. All members are safe to call from parallel work. Extensions receive
/// one event at a time.
/// </summary>
public sealed class CodedRun : IDisposable
{
    // Names built from data create new definitions. Unused ones make room for others.
    internal const int MaxDefinitions = 1024;
    // Exceptions of steps that the code around them has neither passed on nor finished with.
    internal const int MaxFaults = 64;
    private const string Root = ExtensionDispatchTrackingParticipant.CodeRootId;
    internal static readonly CodedRun None = new();

    internal sealed class Item(Definition definition, Item? parent)
    {
        internal Definition Definition { get; } = definition;
        internal Item? Parent { get; } = parent;
        internal int Children { get; set; }
        /// <summary>Open frames and undecided faults that still need the definition.</summary>
        internal int Uses { get; set; }
    }

    /// <summary>One execution of a scope or a step, or the run itself.</summary>
    internal sealed class Frame(CodedRun run, Frame? parent, Item item, ActivityInfo info) : IDisposable
    {
        internal CodedRun Run { get; } = run;
        internal Frame? Parent { get; } = parent;
        internal Item Item { get; } = item;
        internal ActivityInfo Info { get; } = info;
        internal Frame? Outer { get; private set; }
        internal bool Ended { get; set; }
        /// <summary>Open runs that began here. <see cref="SuperCode"/> writes it under its lock.</summary>
        internal volatile int Nested;

        /// <summary>Make this the parent of what the calling code reports next.</summary>
        internal Frame Enter()
        {
            Outer = SuperCode.Alive(SuperCode.Current);
            SuperCode.Current = this;
            return this;
        }

        /// <summary>Let the calling code go on beside this frame, which stays open.</summary>
        internal void Leave() => SuperCode.Current = Outer;

        internal void End(Exception? error)
        {
            if (ReferenceEquals(SuperCode.Current, this)) SuperCode.Current = Outer;
            Run.End(this, error, error);
        }

        /// <summary>End with the outcome of a task that has completed.</summary>
        internal void EndWith(Task task)
        {
            if (task.Exception is { InnerExceptions.Count: > 1 } group)
            {
                // The caller gets the first one from await and all of them from Wait.
                Run.End(this, group, null);
                return;
            }
            Exception? error = task.Exception?.InnerException;
            if (task.IsCanceled)
            {
                // Only this returns the exception that canceled the task.
                try { task.GetAwaiter().GetResult(); }
                catch (Exception ex) { error = ex; }
            }
            Run.End(this, error, error);
        }

        // A using statement does not tell whether an exception is passing through.
        public void Dispose() => End(null);
    }

    private sealed class Fault(Exception[] causes, Frame source)
    {
        /// <summary>What the step raised, without the exceptions of steps that it waited for.</summary>
        internal Exception[] Causes { get; } = causes;
        internal Frame Source { get; } = source;
        /// <summary>The frames whose code has the exceptions now. Several can wait for the same task.</summary>
        internal HashSet<Frame> At { get; } = new();

        internal bool Raised(Exception cause) => Causes.Any(item => ReferenceEquals(item, cause));
    }

    private sealed class Unobserved : IDisposable
    {
        internal static readonly Unobserved Instance = new();
        public void Dispose() { }
    }

    private readonly object _gate = new();
    private readonly Dictionary<(string Parent, bool Scope, string Name), Item> _definitions = new();
    private readonly List<Fault> _faults = new();
    private readonly RunConfigurationState _state = new();
    private readonly ExtensionDispatchTrackingParticipant? _dispatcher;
    private readonly Frame? _root;
    private long _number, _instance = 1;
    private int _nextSweep = MaxDefinitions;
    private volatile bool _ended;
    private TraceContext? _finalTrace;

    private CodedRun() { }

    private CodedRun(string name, IExecutorRuntime? runtime, Guid id, Dictionary<string, string>? configuration,
        Dictionary<string, SecureString>? credentials, TraceInputs trace, IEnumerable<IActivityExtension>? extensions,
        IActivitiesSettingsReader? projectSettings)
    {
        WorkflowInstanceId = id;
        var root = new Item(new(new CodeWorkflow(name), 0, null) { Id = Root }, null);
        var dispatcher = ExtensionDispatchTrackingParticipant.ForCode(root.Definition,
            extensions == null ? null : ExtensionRegistry.ForHost(extensions), projectSettings);
        var result = SuperAttacher.Begin(dispatcher, id, type =>
            type == typeof(IExecutorRuntime) ? runtime : type == typeof(RunConfigurationState) ? _state : null,
            configuration, credentials, trace);
        _root = new Frame(this, null, root, Describe(root.Definition, _instance.ToString(CultureInfo.InvariantCulture)));
        if (result.Status.State != SuperAttachState.Attached)
        {
            dispatcher.Stop();
            dispatcher.Dispose();
            _state.Dispose();
            SuperInitialize.ThrowIfRequested(result);
        }
        else
        {
            _dispatcher = dispatcher;
            lock (_gate)
            {
                Emit(new WorkflowInstanceRecord(id, ++_number, Root, WorkflowInstanceStates.Started));
                Emit(new ActivityScheduledRecord(id, ++_number, null, _root.Info));
                Emit(new ActivityStateRecord(id, ++_number, _root.Info, ActivityStates.Executing));
            }
        }
        _root.Enter();
        SuperCode.Enter(this, _root.Outer);
    }

    internal static CodedRun Begin(string name, IExecutorRuntime? runtime = null, Guid? id = null,
        Dictionary<string, string>? configuration = null, Dictionary<string, SecureString>? credentials = null,
        TraceInputs trace = default, IEnumerable<IActivityExtension>? extensions = null,
        IActivitiesSettingsReader? projectSettings = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new(name, runtime, id ?? Guid.NewGuid(), configuration, credentials, trace, extensions, projectSettings);
    }

    /// <summary>The ID that every event of this run carries.</summary>
    public Guid WorkflowInstanceId { get; }

    /// <summary>Job, workflow and trace identity. Null when Super is disabled or could not attach.</summary>
    public RunContext? Context => _dispatcher?.ContextFor(WorkflowInstanceId);

    /// <summary>
    /// W3C trace context of this run. Send it as the header <c>traceparent</c> or as the job argument
    /// <c>in_TraceParent</c>. Null when Super is disabled or could not attach.
    /// </summary>
    public string? TraceParent => Trace?.TraceParent;

    /// <summary>What the caller's tracing systems added. Send it along as <c>tracestate</c> unless it is null.</summary>
    public string? TraceState => Trace?.TraceState;

    // The end of the run removes its spans, and with them the ID that the next system should refer to.
    private TraceContext? Trace => _ended ? _finalTrace : _dispatcher?.TraceContextFor(WorkflowInstanceId);

    /// <summary>Current attachment, extensions, sinks and counters, as Get Super Status reports them.</summary>
    public SuperStatus Status => _state.Health.Snapshot(_state.Current);

    internal bool Ended => _ended;
    internal bool Attached => _dispatcher != null;
    internal int DefinitionCount => _definitions.Count;
    internal int NextSweep => _nextSweep;

    // An extension that runs steps itself must not start another event inside the current one. Its steps are not the
    // work of the run around it either, for example while that run's code starts or completes a nested run.
    private bool Observed => Attached && !_ended && !RuntimeScope.Active;

    /// <summary>
    /// Group the steps up to the disposal of the result, like a Super Scope. The scope always closes normally,
    /// also when an exception leaves it. Interceptors for Super Scope do not apply to code.
    /// </summary>
    public IDisposable Scope(string name) => (IDisposable?)Open(name, scope: true)?.Enter() ?? Unobserved.Instance;

    /// <summary>Run the action and report its start, duration and outcome. An exception reaches the caller unchanged.</summary>
    /// <remarks>
    /// The outcome is Canceled for an <see cref="OperationCanceledException"/> that does not come from a
    /// timeout, also inside an <see cref="AggregateException"/> with nothing else. The action always runs,
    /// also when Super is disabled.
    /// </remarks>
    public void Step(string name, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Step(name, () =>
        {
            action();
            return true;
        });
    }

    /// <inheritdoc cref="Step(string, Action)"/>
    public T Step<T>(string name, Func<T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var frame = Open(name, scope: false)?.Enter();
        T result;
        try { result = action(); }
        catch (Exception ex)
        {
            frame?.End(ex);
            throw;
        }
        frame?.End(null);
        return result;
    }

    /// <inheritdoc cref="Step(string, Action)"/>
    public Task Step(string name, Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return StepAsync(name, action, static ended => ended.Unwrap());
    }

    /// <inheritdoc cref="Step(string, Action)"/>
    public Task<T> Step<T>(string name, Func<Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return StepAsync(name, action, static ended => ended.Unwrap());
    }

    // Not async itself. C# also picks Func<Task> for () => { throw ...; }, and the caller of such a step has no
    // reason to await it. An exception from the synchronous part must reach the caller at once.
    private TTask StepAsync<TTask>(string name, Func<TTask> action, Func<Task<TTask>, TTask> unwrap) where TTask : Task
    {
        var frame = Open(name, scope: false)?.Enter();
        TTask task;
        try { task = action(); }
        catch (Exception ex)
        {
            frame?.End(ex);
            throw;
        }
        if (frame == null) return task;
        // Parallel siblings keep their common parent.
        frame.Leave();
        if (task == null)
        {
            frame.End(null);
            return task!;
        }
        // The caller receives a copy of the task that completes after the step was reported. An async method would
        // keep only the first of several exceptions and end as canceled if a failure contains a cancellation.
        return unwrap(task.ContinueWith(_ =>
        {
            frame.EndWith(task);
            return task;
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
    }

    /// <summary>
    /// Send a business event with filtered properties to the registered sinks that accept records, independently
    /// of activity rules and sampling. Returns false if none accepted it. Keep sensitive data out of the name.
    /// </summary>
    public bool Track(string name, IReadOnlyDictionary<string, object?>? properties = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!Observed) return false;
        using var scope = new RuntimeScope(_state.Current?.Runtime, _state.Current);
        try
        {
            var run = Context!;
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            if (properties != null)
                foreach (var (key, value) in _dispatcher!.Policy.Redaction.SerializeProperties(properties)) fields[key] = value;
            // Set last, so no property can replace the identity.
            fields[TelemetryConventions.WorkflowInstanceId] = WorkflowInstanceId.ToString("D");
            fields[TelemetryConventions.TraceId] = run.TraceId;
            if (run.JobId is { } job) fields[TelemetryConventions.JobKey] = job.ToString("D");
            lock (_gate)
                return !_ended && _dispatcher!.TryPublishRecord(new SinkEvent(name, fields, DateTime.UtcNow), requireRecord: false);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D014", "Could not send a coded event.", TraceEventType.Warning);
            return false;
        }
    }

    /// <summary>
    /// Record a value of a metric, such as an amount or the length of a list. Each name has one instrument and unit per run.
    /// Never throws. Returns false if a rule hides the current step, the name, the unit or the value is not valid or no
    /// destination takes the value, for example because its name already has another instrument or unit.
    /// </summary>
    /// <param name="name">Fixed name, such as <c>invoice.amount</c>. Put variable data into attributes.</param>
    /// <param name="value">A finite number.</param>
    /// <param name="unit">Optional UCUM code, such as <c>s</c> or <c>{page}</c>.</param>
    /// <param name="instrument">How a destination aggregates the values.</param>
    /// <param name="attributes">Attributes with few different values. Keep sensitive data out.</param>
    public bool RecordMetric(string name, double value, string? unit = null, MetricInstrument instrument = MetricInstrument.Histogram,
        IReadOnlyDictionary<string, object?>? attributes = null) =>
        Record(instrument == MetricInstrument.Gauge ? MetricKind.Gauge : MetricKind.Histogram, name, value, unit, attributes);

    /// <summary>Add to a counter, such as processed pages. The other rules are those of <see cref="RecordMetric"/>.</summary>
    /// <param name="name">Fixed name, such as <c>invoice.pages</c>. Put variable data into attributes.</param>
    /// <param name="increment">Zero or more.</param>
    /// <param name="unit">Optional UCUM code, such as <c>{page}</c>.</param>
    /// <param name="attributes">Attributes with few different values. Keep sensitive data out.</param>
    public bool IncrementCounter(string name, double increment = 1, string? unit = null,
        IReadOnlyDictionary<string, object?>? attributes = null) => Record(MetricKind.Counter, name, increment, unit, attributes);

    private bool Record(MetricKind kind, string name, double value, string? unit, IReadOnlyDictionary<string, object?>? attributes)
    {
        string? problem;
        unit = CustomMetrics.NormalizeUnit(unit);
        lock (_gate)
        {
            if (!Observed) return false;
            problem = _dispatcher!.TakesMetrics ? CustomMetrics.Validate(kind, name, value, unit) : CustomMetrics.NoDestination;
            if (problem == null)
                return _dispatcher.RecordMetric(Around().Item.Definition.Id, kind, name, value, unit, attributes?.ToArray() ?? []);
        }
        if (_state.Health.FirstMetricWarning(problem == CustomMetrics.NoDestination))
            DiagnosticLog.Write(_state.Current?.Runtime, CustomMetrics.DiagnosticCode, CustomMetrics.Explain(problem), TraceEventType.Warning);
        return false;
    }

    /// <summary>
    /// Write one audit record of a call to a model, a tool or an agent, for the step that runs this code. Call it in
    /// a <c>finally</c> block. The same <paramref name="call"/> produces one record at most. Never throws because of
    /// a problem with the record. Returns false if no sink accepted it.
    /// </summary>
    public bool TryRecordAiCall(AiCall call)
    {
        ArgumentNullException.ThrowIfNull(call);
        lock (_gate) return Observed && _dispatcher!.TryRecordAiCall(WorkflowInstanceId, Around().Info, call);
    }

    // The budget gate for coded calls of other packages. See ExtensionDispatchTrackingParticipant.EnsureAiBudget.
    internal void EnsureAiBudget()
    {
        lock (_gate) if (Observed) _dispatcher!.EnsureAiBudget(step: null);
    }

    /// <summary>
    /// Report the end of the run and flush the sinks. Pass the exception that ended it, if any. A cancellation
    /// ends the run as Canceled, by the same rule as for a step. Later calls have no effect.
    /// </summary>
    public void Complete(Exception? exception = null) => Finish(() =>
    {
        bool canceled = IsCancellation(exception);
        if (exception == null || canceled)
        {
            Emit(State(_root!, canceled ? ActivityStates.Canceled : ActivityStates.Closed));
            Emit(new WorkflowInstanceRecord(WorkflowInstanceId, ++_number, Root,
                canceled ? WorkflowInstanceStates.Canceled : WorkflowInstanceStates.Completed));
            return;
        }
        // Same order as CoreWF. The fault belongs to the step that raised it, or to the run itself. Several
        // parallel steps can end a run together. A step that was repeated can raise one exception again,
        // for example by awaiting the same task. Then only the last attempt ended the run. A step that waited
        // for others counts only for what no other step raised, and so does the run.
        var ended = Failures(exception).Select(cause => _faults.LastOrDefault(fault => fault.Raised(cause))).ToHashSet();
        var known = _faults.Where(ended.Contains).Select(fault => fault.Source).ToList();
        if (known.Count == 0) Emit(State(_root!, ActivityStates.Faulted));
        else if (ended.Contains(null)) known.Add(_root!);
        foreach (var frame in known.DefaultIfEmpty(_root!))
        {
            Emit(Propagation(frame.Info, null, exception));
            Emit(new WorkflowInstanceUnhandledExceptionRecord(WorkflowInstanceId, ++_number, Root, frame.Info, exception));
        }
        if (known.Count > 0) Emit(State(_root!, ActivityStates.Faulted));
        Emit(new WorkflowInstanceRecord(WorkflowInstanceId, ++_number, Root, WorkflowInstanceStates.Terminated));
    });

    /// <summary>End a run that <see cref="Complete"/> did not finish, with an unknown result (Aborted).</summary>
    public void Dispose() => Finish(() =>
        Emit(new WorkflowInstanceRecord(WorkflowInstanceId, ++_number, Root, WorkflowInstanceStates.Aborted)));

    private void Finish(Action report)
    {
        lock (_gate)
        {
            if (_ended) return;
            _finalTrace = Trace;
            _ended = true;
            if (_dispatcher != null) report();
            _faults.Clear();
            _definitions.Clear();
        }
        SuperCode.Leave(this, _root?.Outer);
        if (SuperCode.Current?.Run == this) SuperCode.Current = _root!.Outer;
    }

    private Frame? Open(string name, bool scope)
    {
        name ??= string.Empty;
        // The code still belongs to this run. Without a frame, its static calls would report to the run around it.
        if (!Attached && _root != null && !_ended) return new Frame(this, _root, _root.Item, _root.Info);
        lock (_gate)
        {
            if (!Observed) return null;
            var parent = Around();
            var item = Define(parent.Item, name, scope);
            item.Uses++;
            var frame = new Frame(this, parent, item,
                Describe(item.Definition, (++_instance).ToString(CultureInfo.InvariantCulture)));
            Emit(new ActivityScheduledRecord(WorkflowInstanceId, ++_number, parent.Info, frame.Info));
            Emit(State(frame, ActivityStates.Executing));
            return frame;
        }
    }

    // The closest frame of this run. Code inside a nested run, also when it is late, belongs to the step
    // that began that run.
    private Frame Around()
    {
        var around = SuperCode.Current;
        while (around != null && around.Run != this) around = around.Outer;
        return Living(around ?? _root!);
    }

    // Reports the given exception for the step. Without one, the first that no other step raised.
    private void End(Frame frame, Exception? error, Exception? reported)
    {
        lock (_gate)
        {
            if (frame.Ended || frame == _root || !Attached) return;
            frame.Ended = true;
            frame.Item.Uses--;
            if (_ended) return;

            var state = error == null ? ActivityStates.Closed
                : IsCancellation(error) ? ActivityStates.Canceled : ActivityStates.Faulted;
            // A step decides about the exceptions of its own steps when it ends. A scope cannot see them.
            var failures = Failures(error).ToArray();
            var next = Living(frame.Parent!);
            var passed = new HashSet<Fault>();
            foreach (var fault in _faults.Where(fault => fault.At.Remove(frame)).ToArray())
            {
                if (frame.Item.Definition.Activity is CodeScope || failures.Any(fault.Raised)) passed.Add(fault);
                else if (fault.At.Count == 0) Settle(fault);
            }
            foreach (var fault in passed) fault.At.Add(next);
            Emit(State(frame, state));
            if (state != ActivityStates.Faulted) return;
            // A step can also wait for the task of any other step, which may still be inside a third one.
            var known = _faults.Where(fault => failures.Any(fault.Raised) &&
                (passed.Contains(fault) || error is AggregateException)).ToArray();
            foreach (var fault in known) fault.At.Add(next);
            var own = failures.Where(cause => !known.Any(fault => fault.Raised(cause))).ToArray();
            var source = known.LastOrDefault();
            if (own.Length > 0)
            {
                _dispatcher!.Restrict(frame.Item.Definition.Id, own);
                if (_faults.Count == MaxFaults) Settle(_faults[0]);
                _faults.Add(source = new(own, frame) { At = { next } });
                frame.Item.Uses++;
            }
            // Parallel steps can fail before their common parent does, and a handler can hold one fault only.
            // So each fault waits under its own key instead of its parent's.
            Emit(Propagation(source!.Source.Info, source.Source.Info, reported ?? own.Append(failures[0]).First()));
        }
    }

    // HttpClient reports its timeout as a cancellation. Task.Wait wraps one that is none.
    private static bool IsCancellation(Exception? error) => error is AggregateException { InnerExceptions.Count: > 0 } group
        ? group.InnerExceptions.All(IsCancellation)
        : error is OperationCanceledException { InnerException: not TimeoutException };

    // The exceptions that are neither cancellations nor wrappers. Parallel, Task.Wait and Task.Result wrap those of their steps.
    private static IEnumerable<Exception> Failures(Exception? error) =>
        error is AggregateException { InnerExceptions.Count: > 0 } group ? group.InnerExceptions.SelectMany(Failures)
        : error == null || IsCancellation(error) ? [] : [error];

    private void Settle(Fault fault)
    {
        _faults.Remove(fault);
        fault.Source.Item.Uses--;
        Emit(new CodeFaultHandled(fault.Source.Info.InstanceId, ++_number), DateTime.UtcNow);
    }

    // Work that nobody awaited can outlive its step.
    private static Frame Living(Frame frame)
    {
        while (frame.Ended && frame.Parent != null) frame = frame.Parent;
        return frame;
    }

    private Item Define(Item parent, string name, bool scope)
    {
        var key = (parent.Definition.Id, scope, name);
        if (_definitions.TryGetValue(key, out var item)) return item;
        if (_definitions.Count >= _nextSweep) Evict();
        // Numbers, because a name can contain data that the redaction rules withhold.
        item = new(new(scope ? new CodeScope(name) : new CodeStep(name), parent.Definition.Depth + 1, parent.Definition.Id)
            { Id = $"{parent.Definition.Id}.{++parent.Children}" }, parent);
        _dispatcher!.Define(item.Definition, parent.Definition);
        return _definitions[key] = item;
    }

    // Keep each definition in use and all those around it. A scope can close before a step that began in it,
    // and its name can still decide that the data of this step is withheld.
    private void Evict()
    {
        var needed = new HashSet<Item>();
        foreach (var item in _definitions.Values)
            if (item.Uses > 0)
                for (var current = item; current != null && needed.Add(current); current = current.Parent) { }
        foreach (var (key, item) in _definitions)
        {
            if (needed.Contains(item)) continue;
            _definitions.Remove(key);
            _dispatcher!.Forget(item.Definition);
        }
        // More steps can be open than the limit. Wait until the number has doubled instead of searching for each new one.
        _nextSweep = Math.Max(MaxDefinitions, 2 * _definitions.Count);
    }

    private static ActivityInfo Describe(Definition definition, string instance) =>
        new(definition.Activity.DisplayName, definition.Id, instance, definition.Activity.GetType().FullName!);

    private ActivityStateRecord State(Frame frame, string state) => new(WorkflowInstanceId, ++_number, frame.Info, state);

    private FaultPropagationRecord Propagation(ActivityInfo source, ActivityInfo? handler, Exception error) =>
        new(WorkflowInstanceId, ++_number, source, handler, isFaultSource: true, error);

    private void Emit(TrackingRecord record) => Emit(record, record.EventTime);
    private void Emit(object record, DateTime time) => _dispatcher!.Observe(record, time);
}
