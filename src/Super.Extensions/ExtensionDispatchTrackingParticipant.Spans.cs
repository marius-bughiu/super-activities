using System.Activities.Tracking;

namespace Super.Extensions;

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    // Absent unless a bound sink accepts spans, so other runs pay for null checks only.
    private SpanTree? _spans;
    private ISpanSink[] _spanSinks = [];
    private bool _spanArguments;
    private DateTime _lastEvent;
    // The job's span leaves after every other one, so that it can carry the run summary. An event that a callback
    // sends in the meantime or later still belongs to it.
    private SpanRecord? _jobSpan;
    private bool _jobEnded;
    private bool Recorded => _spans != null || _jobEnded;
    // Links that a running activity requested, by its instance. Its record follows later.
    private Dictionary<string, SpanLink>? _links;
    internal int OpenSpans => _spans?.OpenCount ?? 0;
    internal int UndecidedFaults => Math.Max(_faults?.Count ?? 0, _spans?.UndecidedCount ?? 0);

    private void SubscribeSpans(ExtensionRegistry registry)
    {
        _spanSinks = registry.OfType<ISpanSink>().Where(static sink => sink.AcceptsSpans).ToArray();
        _spanArguments = _spanSinks.Any(static sink => sink.CapturesArguments);
        // The caller decided for the whole trace. Another decision here would leave it with gaps.
        bool sampled = _metadata?.Trace.Sampled != false;
        if (_spanSinks.Length > 0 && !sampled)
            RunHealth.Warn(TraceContextSource.DiagnosticCode,
                "The caller does not record this trace, so Super sends no spans.", System.Diagnostics.TraceEventType.Information);
        _spans = _spanSinks.Length == 0 || !sampled ? null : _spans ??
            new(id => EnsureMap().TryGetValue(id, out var found) ? found : null, MayExport, Label, SendSpan, () => SecretCount, Recheck);
    }

    /// <summary>The context for a request or message that leaves the job.</summary>
    internal TraceContext TraceContextFor(Guid instanceId) => ContextFor(instanceId).Trace.Current(Recorded);

    /// <summary>The run and the span that telemetry outside the tree belongs to. The trace ID is final from now on.</summary>
    internal (RunContext Run, TraceContext Trace)? Correlation =>
        SpanRun() is { } run ? (run, run.Trace.Current(Recorded)) : null;

    /// <summary>Request a link from the running activity. False if this run sends no spans.</summary>
    internal bool LinkFrom(string instance, TraceContext producer, string? queue, string? item)
    {
        if (_spans == null || _suspended || _stopped) return false;
        (_links ??= new(StringComparer.Ordinal))[instance] = new(producer, Filter(queue), Filter(item));
        return true;

        string? Filter(string? text) => string.IsNullOrWhiteSpace(text) ? null : Policy.Redaction.Redact(text);
    }

    private void ApplyLink(string instance, SpanTree.Node? node)
    {
        if (_links != null && _links.Remove(instance, out var link))
            _spans?.Link(node, link, Shown);
    }

    // What an open activity could still become. Its duration and state are unknown.
    private bool MayExport(Definition item) =>
        Shown(item) && item.Activity is not ISpanStep &&
        SelectsSpan(item.Activity, item.Activity.GetType().FullName ?? string.Empty, ReferenceEquals(item.Activity, _root),
            item.Depth, TimeSpan.MaxValue, faulted: false);

    private bool Shown(Definition item) => SettingsFor(item).ShouldEmit(ActivityStates.Closed);

    private SpanTree.Node? EndSpan(ActivityStateRecord record, DateTime time, Definition definition, TimeSpan? duration,
        bool neverRan, ActivitySettings settings, string name, IReadOnlyDictionary<string, object?>? arguments, int secrets)
    {
        var node = _spans!.Observe(record.Activity, time);
        ApplyLink(record.Activity.InstanceId, node);
        bool step = definition.Activity is ISpanStep;
        if (step) _spans.Apply(record.Activity.InstanceId, node, Shown);
        else _spans.Take(record.Activity.InstanceId, node);
        if (node == null) return null;
        if (step && record.State != ActivityStates.Faulted)
        {
            _spans.Close(node, null, awaitFault: false);
            return node;
        }
        var run = ContextFor(record.InstanceId);
        // The runtime reports a default value for an input that it did not evaluate.
        var ending = new SpanTree.Ending(time, record.State, name, settings.Milestone, neverRan ? null : arguments, neverRan, secrets);
        var item = new Completed(record.Activity.TypeName, SelectionState(record.Activity.InstanceId, record.State),
            ReferenceEquals(definition.Activity, _root), duration, settings, run);
        // An input that fails also stops its activity from running. The next fault record tells it apart
        // from an activity that the runtime only skipped. No fault record follows an unhandled fault.
        node.Skipped = neverRan && !node.Kept;
        bool failed = neverRan && record.State == ActivityStates.Faulted && !_unhandled;
        bool eligible = (!neverRan || failed) && Eligible(item);
        if (eligible) Offer(item, Buffering ? Charge(ending) + 2L * (_spans.Details(node)?.Characters ?? 0) : 0, node);
        // The step above can release earlier children. They may still name this activity as an open parent.
        _spans.Commit(run);
        _spans.Close(node, eligible || neverRan || node.Kept ? ending : null,
            awaitFault: failed || Has(WorkflowEvents.Faults), faulted: record.State == ActivityStates.Faulted);
        _spans.Commit(run);
        return node;
    }

    private long Charge(SpanTree.Ending item)
    {
        long bytes = 512 + 2L * (item.Name?.Length ?? 0);
        // The message of the exception arrives later. Count it now with its greatest length.
        if (item.State == ActivityStates.Faulted && Has(WorkflowEvents.Faults)) bytes += 2L * Policy.Redaction.MaxLength;
        if (item.Arguments == null) return bytes;
        foreach (var (key, value) in item.Arguments)
            bytes += 128 + 2L * key.Length + 2L * ((value as string)?.Length ?? 0);
        return bytes;
    }

    // Rules that hide an activity also hide which exception it threw.
    private SpanFault? Describe(PendingFault fault, bool? handled = null, string? message = null) =>
        FaultDefinition(fault.Source.Id) == null ? null
            : new(fault.Exception.TypeName, fault.Kind, fault.Time, handled, message);

    private void CommitSpans()
    {
        if (_spans != null && _run is { } run) _spans.Commit(run, force: true);
    }

    // An abort, an unload or a disposal leaves activities without a terminal record. They count towards
    // the volume limits like the others. A parent that an exported child names follows outside them.
    private List<(ActivityGroup Group, bool Root)>? Unfinished()
    {
        if (_spans is not { } tree || SpanRun() is not { } run) return null;
        List<(ActivityGroup, bool)>? result = null;
        foreach (var node in tree.Open())
            if (node is { Kept: false, Start: not null, Definition: { } item } && !Timings.NotStarted(node.Instance) && MayExport(item))
                (result ??= new()).Add((new() { Span = node }, ReferenceEquals(item.Activity, _root) || item.Activity is ISpanScope));
        if (result != null) Tail(run);
        return result;
    }

    private RunContext? SpanRun() => _run ?? (Instance is { } instance ? ContextFor(instance.Id) : null);

    private void FinishSpans(RunOutcome? outcome, DateTime end)
    {
        if (_spans is not { } tree) return;
        _spans = null;
        if (_firstEvent is not { } start || SpanRun() is not { } run) return;

        tree.Commit(run, force: true);
        // Export how long the unfinished ones were observed, without guessing how they ended.
        // A parent follows its child. Naming it here can keep another one, which the next pass closes.
        while (tree.Open().Where(static node => node.Kept).ToArray() is { Length: > 0 } unfinished)
        {
            foreach (var node in unfinished)
            {
                // Without a start only the inputs of this activity were running.
                bool neverRan = Timings.NotStarted(node.Instance);
                tree.Close(node, new(end, neverRan ? "Scheduled" : ActivityStates.Executing, NeverRan: neverRan), awaitFault: false);
            }
            tree.Commit(run);
        }
        var root = _root != null && EnsureMap().TryGetValue(IsCode ? CodeRootId : _root.Id, out var found) && MayExport(found) ? SafeName(found) : null;
        var name = new[] { run.ProcessName, root }.FirstOrDefault(static text => !string.IsNullOrWhiteSpace(text)) ?? "Workflow";
        _jobSpan = tree.Job(run, name, start, end, outcome, _unhandled, _unloaded);
        _jobEnded = true;
    }

    private (string Name, string? Milestone) Label(Definition item) =>
        (SafeName(item), Policy.Rules.For(item.Activity).SafeFor(Policy.Redaction).Milestone);

    private string SafeName(Definition item) =>
        Policy.Redaction.Redact(item.Activity.DisplayName) ?? ValueRedaction.RedactedValue;

    private void SendSpan(SpanRecord span)
    {
        foreach (var sink in _spanSinks)
        {
            if (Skip(sink)) continue;
            try
            {
                sink.OnSpan(span);
                Failures.RecordSuccess(sink, nameof(ISpanSink.OnSpan));
            }
            catch (Exception ex)
            {
                Failures.RecordFailure(sink, nameof(ISpanSink.OnSpan), span.Name, ex, includeMessage: false);
            }
        }
    }
}
