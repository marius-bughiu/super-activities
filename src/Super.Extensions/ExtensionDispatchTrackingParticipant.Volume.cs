using System.Activities.Tracking;
using System.Diagnostics;

namespace Super.Extensions;

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    // One entry per terminal activity, even if several extensions submit to different sinks.
    // Only detached, already-redacted snapshots and their destinations may cross callbacks.
    private sealed class ActivityGroup
    {
        internal List<(SinkPipeline Target, SinkEvent Snapshot)>? Pending;
        internal bool Selected;

        internal void Send()
        {
            Selected = true;
            if (Pending == null) return;
            foreach (var (target, item) in Pending) target.AdmitDeferred(item);
            Pending = null;
        }
    }

    private ActivityTail<ActivityGroup>? _tail;
    private ActivityGroup? _group;
    private bool _filtered, _keepVolume, _rebindVolume;
    // Relative to the tracked root, independent of other observers' hierarchy subscriptions.
    private int _definitionDepth;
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

    internal bool Stage(ExtensionExecutionContext context, SinkPipeline target, SinkEvent item)
    {
        if (_filtered) return true;
        var volume = Policy.Volume;
        if (_group == null)
        {
            bool faulted = context.State == ActivityStates.Faulted;
            if (!context.Settings.ShouldEmit(context.State) ||
                !volume.Allows(context.Activity.TypeName, context.IsRoot, _definitionDepth, context.Duration, faulted))
            {
                _filtered = true;
                Interlocked.Increment(ref context.Run.Volume.Filters);
                return true;
            }

            _tail ??= new(volume, static group => group.Send(), statistics: context.Run.Volume);
            if (_rebindVolume)
            {
                _tail.Rebind(volume);
                _rebindVolume = false;
            }
            if (_keepVolume) _tail.KeepRun();
            _group = new();
            long bytes = volume.Immediate || _tail.Fallback ? 0 : Charge(item);
            _tail.Add(_group, bytes, context.IsRoot, faulted, context.Duration);
        }
        else if (_tail!.BufferedCount > 0) _tail.Extend(Charge(item));

        // Immediate and overflow decisions can already have released this group.
        if (_group.Selected) return target.AdmitPrepared(item);
        if (_tail.BufferedCount > 0) (_group.Pending ??= new()).Add((target, item));
        return true;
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
        _group = null;
        _filtered = false;
        _flushes = null;
    }

    private void CompleteVolume(bool failed, TimeSpan? elapsed)
    {
        if (_tail == null && _flushes == null) return;
        if (_stopped || _suspended || Configuration?.Failed == true) DiscardVolume();
        _tail?.Complete(failed, elapsed);
        _tail = null;
        if (_metadata?.Volume is { } stats && (stats.Fallback || stats.Limited > 0 || stats.Discarded > 0))
            RunHealth.Warn("SUPER-D011", $"Activity volume selected {stats.Selected}, limited {stats.Limited}, " +
                $"fallback {stats.Fallback}, overflow dropped {stats.OverflowDropped}, discarded {stats.Discarded}.",
                TraceEventType.Warning);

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
