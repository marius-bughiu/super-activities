using System.Activities.Tracking;
using System.Diagnostics;

namespace Super.Extensions;

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    // One entry per terminal activity, even if several extensions submit to different sinks.
    // Only detached, already-redacted snapshots and their destinations may cross callbacks.
    private sealed class ActivityGroup
    {
        internal List<(SinkPipeline Target, SinkEvent Snapshot, Action<SinkEvent>? OnPrepared)>? Pending;
        internal SpanTree.Node? Span;
        internal int Secrets;
        internal bool Selected;

        // The workflow can have learned a credential while the events waited.
        internal void Send(int secrets)
        {
            Selected = true;
            if (Pending == null) return;
            foreach (var (target, item, onPrepared) in Pending)
                if (secrets == Secrets) target.AdmitDeferred(item);
                else target.FilterAndAdmitDeferred(item, onPrepared);
            Pending = null;
        }
    }

    private ActivityTail<ActivityGroup>? _tail;
    private ActivityGroup? _group;
    private bool _filtered, _keepVolume, _rebindVolume;
    // Relative to the tracked root, independent of other observers' hierarchy subscriptions.
    private int _definitionDepth;
    // Belongs to the same record as the depth.
    private System.Activities.Activity? _definitionActivity;
    private Dictionary<IActivityExtension, Action>? _flushes;
    private DateTime? _firstEvent;

    internal void RequestFlush(IActivityExtension source, Action flush) =>
        (_flushes ??= new(ReferenceEqualityComparer.Instance))[source] = flush;

    private void KeepVolume()
    {
        _keepVolume = true;
        _tail?.KeepRun();
    }

    // A record that must survive sampling still honors the activity level and type filters.
    // The minimum duration is a latency threshold, so it never hides one.
    internal bool AllowsRecord(ExtensionExecutionContext context) => context.Settings.ShouldEmit(context.State) &&
        Policy.Volume.Allows(context.Activity.TypeName, context.IsRoot, _definitionDepth, TimeSpan.MaxValue,
            faulted: context.State == ActivityStates.Faulted);

    // What the shared decision depends on. Every sink and the span tree see the same record.
    private readonly record struct Completed(string Type, string State, bool Root, TimeSpan? Duration,
        ActivitySettings Settings, RunContext Run);

    internal bool Stage(ExtensionExecutionContext context, SinkPipeline target, SinkEvent item, Action<SinkEvent>? onPrepared)
    {
        var activity = new Completed(context.TypeName, SelectionState(context.InstanceId, context.State), context.IsRoot,
            context.Duration, context.Settings, context.Run);
        if (!Eligible(activity)) return true;
        Offer(activity, Buffering ? Charge(item) : 0);

        // Immediate and overflow decisions can already have released this group.
        if (_group!.Selected) return target.AdmitPrepared(item);
        if (_tail!.BufferedCount > 0) (_group.Pending ??= new()).Add((target, item, onPrepared));
        return true;
    }

    // The runtime cancels a Start Span if a handler around it takes a fault from inside. For the selection it failed.
    private string SelectionState(string instance, string state) =>
        state == ActivityStates.Canceled && _spans?.LeftByFault(instance) == true ? ActivityStates.Faulted : state;

    private bool Eligible(in Completed activity)
    {
        if (_group != null || _filtered) return !_filtered;
        if (activity.Settings.ShouldEmit(activity.State) && SelectsSpan(_definitionActivity!, activity.Type, activity.Root,
            _definitionDepth, activity.Duration, activity.State == ActivityStates.Faulted)) return true;
        _filtered = true;
        Interlocked.Increment(ref activity.Run.Volume.Filters);
        return false;
    }

    // Immediate and fallback decisions keep nothing, so only a buffered item needs its size.
    private bool Buffering => !Policy.Volume.Immediate && (_rebindVolume || _tail is not { Fallback: true });

    // The first submission makes the decision. Later ones for the same activity join it.
    private void Offer(in Completed activity, long bytes, SpanTree.Node? span = null)
    {
        if (_group != null)
        {
            _group.Span ??= span;
            if (_group.Selected) KeepSpan(span);
            else if (_tail!.BufferedCount > 0) _tail.Extend(bytes);
            return;
        }

        _group = new() { Span = span, Secrets = SecretCount };
        Tail(activity.Run).Add(_group, bytes, activity.Root || _definitionActivity is ISpanScope,
            activity.State == ActivityStates.Faulted, activity.Duration);
    }

    private ActivityTail<ActivityGroup> Tail(RunContext run)
    {
        var volume = Policy.Volume;
        _tail ??= new(volume, Release, statistics: run.Volume);
        if (_rebindVolume)
        {
            _tail.Rebind(volume);
            _rebindVolume = false;
        }
        if (_keepVolume) _tail.KeepRun();
        return _tail;
    }

    private void Release(ActivityGroup group)
    {
        group.Send(SecretCount);
        KeepSpan(group.Span);
    }

    private void KeepSpan(SpanTree.Node? span)
    {
        if (span != null) _spans?.Keep(span);
    }

    // Budget the UTF-16 contents plus a fixed allowance for the snapshot, collection
    // and entries. Charge repeated names and values at every destination.
    private static long Charge(SinkEvent item)
    {
        long bytes = 512 + 2L * item.Name.Length;
        foreach (var pair in item.Properties)
            bytes += 128 + 2L * pair.Key.Length + 2L * (pair.Value?.Length ?? 0);
        return bytes;
    }

    private void DiscardVolume()
    {
        _tail?.Discard();
        _rebindVolume = _tail != null;
        _spans?.Reset(paused: !Ready);
        _group = null;
        _filtered = false;
        _flushes = null;
    }

    // Without an outcome the run left this host early, for example on an unload or an abort.
    private void FinishActivities(RunOutcome? outcome = null, DateTime? time = null)
    {
        if (_tail == null && _flushes == null && _spans == null && _summarizer == null) return;
        if (_stopped || _suspended || Configuration?.Failed == true)
        {
            DiscardVolume();
            _spans = null;
            _summarizer = null;
            _usage = null;
        }
        List<(ActivityGroup Group, bool Root)>? unfinished = null;
        try { unfinished = Unfinished(); }
        catch (Exception ex) { Failures.RecordDispatcherFailure("span tree", ex); }
        _tail?.Complete(failed: outcome != RunOutcome.Closed, elapsed: time - _firstEvent, unfinished);
        _tail = null;
        // Every selection is known now, so the remaining spans can name their final parents.
        try { FinishSpans(outcome, time ?? _lastEvent); }
        catch (Exception ex) { Failures.RecordDispatcherFailure("span tree", ex); }
        if (_metadata?.Volume is { } stats && (stats.Fallback || stats.Limited > 0 || stats.Discarded > 0))
            RunHealth.Warn("SUPER-D011", $"Activity volume selected {stats.Selected}, limited {stats.Limited}, " +
                $"fallback {stats.Fallback}, overflow dropped {stats.OverflowDropped}, discarded {stats.Discarded}.",
                TraceEventType.Warning);
    }

    /// <summary>Send the job span and the summary, then flush. Does nothing the second time.</summary>
    private void FinishDelivery(RunOutcome? outcome = null)
    {
        SendSummary(outcome);
        // Every sink starts now, so their waits below overlap.
        if (_unloaded) Configuration?.Health.Sinks.BeginFlush();
        var actions = _flushes;
        _flushes = null;
        if (actions == null) return;
        foreach (var flush in actions.Values)
        {
            try { flush(); }
            catch (Exception ex) { Failures.RecordDispatcherFailure("activity flush", ex); }
        }
    }
}
