using System.Activities.Tracking;

namespace Super.Extensions;

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    // Absent unless a bound sink accepts spans, so other runs pay for null checks only.
    private SpanTree? _spans;
    private ISpanSink[] _spanSinks = [];
    private bool _spanArguments;
    private DateTime _lastEvent;
    internal int OpenSpans => _spans?.OpenCount ?? 0;
    internal int UndecidedFaults => Math.Max(_faults?.Count ?? 0, _spans?.UndecidedCount ?? 0);

    private void SubscribeSpans(ExtensionRegistry registry)
    {
        _spanSinks = registry.OfType<ISpanSink>().Where(static sink => sink.AcceptsSpans).ToArray();
        _spanArguments = _spanSinks.Any(static sink => sink.CapturesArguments);
        _spans = _spanSinks.Length == 0 ? null : _spans ??
            new(id => EnsureMap().TryGetValue(id, out var found) ? found : null, MayExport, Label, SendSpan);
    }

    // What an open activity could still become. Its duration and state are unknown.
    private bool MayExport(Definition item) =>
        Policy.Rules.For(item.Activity).ShouldEmit(ActivityStates.Closed) &&
        Policy.Volume.Allows(item.Activity.GetType().FullName ?? string.Empty, ReferenceEquals(item.Activity, _root),
            item.Depth, TimeSpan.MaxValue, faulted: false);

    private void EndSpan(ActivityStateRecord record, DateTime time, Definition definition, TimeSpan? duration,
        bool neverRan, ActivitySettings settings, string name, IReadOnlyDictionary<string, object?>? arguments)
    {
        if (_spans?.Observe(record.Activity, time) is not { } node) return;
        var run = ContextFor(record.InstanceId);
        // The runtime reports a default value for an input that it did not evaluate.
        var ending = new SpanTree.Ending(time, record.State, name, settings.Milestone, neverRan ? null : arguments, neverRan);
        var item = new Completed(record.Activity.TypeName, record.State, ReferenceEquals(definition.Activity, _root),
            duration, settings, run);
        // An input that fails also stops its activity from running. The next fault record tells it apart
        // from an activity that the runtime only skipped. No fault record follows an unhandled fault.
        node.Skipped = neverRan && !node.Kept;
        bool failed = neverRan && record.State == ActivityStates.Faulted && !_unhandled;
        bool eligible = (!neverRan || failed) && Eligible(item);
        if (eligible) Offer(item, Buffering ? Charge(ending) : 0, node);
        // The step above can release earlier children. They may still name this activity as an open parent.
        _spans.Commit(run);
        _spans.Close(node, eligible || neverRan || node.Kept ? ending : null,
            awaitFault: failed || Has(WorkflowEvents.Faults));
        _spans.Commit(run);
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

    private void FinishSpans(RunOutcome? outcome, DateTime end)
    {
        if (_spans is not { } tree) return;
        _spans = null;
        if (_firstEvent is not { } start) return;
        var run = _run ?? (Instance is { } instance ? ContextFor(instance.Id) : null);
        if (run == null) return;

        // An abort, an unload or a disposal leaves activities without a terminal record.
        // Export how long they were observed, without guessing how they ended.
        foreach (var node in tree.Open())
        {
            if (node.Definition is not { } definition ||
                !node.Kept && (node.Start == null || !MayExport(definition))) continue;
            // Without a start only the inputs of this activity were running.
            bool neverRan = Timings.NotStarted(node.Instance);
            node.Skipped = neverRan && !node.Kept;
            tree.Keep(node);
            tree.Close(node, new(end, neverRan ? "Scheduled" : ActivityStates.Executing, NeverRan: neverRan), awaitFault: false);
        }
        tree.Commit(run, force: true);
        var root = _root != null && EnsureMap().TryGetValue(_root.Id, out var found) && MayExport(found) ? SafeName(found) : null;
        var name = new[] { run.ProcessName, root }.FirstOrDefault(static text => !string.IsNullOrWhiteSpace(text)) ?? "Workflow";
        SendSpan(tree.Job(run, name, start, end, outcome, _unhandled));
        foreach (var sink in _spanSinks)
            if (!Skip(sink)) RequestFlush(sink, sink.FlushSpans);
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
