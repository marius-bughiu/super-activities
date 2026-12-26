using System.Activities;

namespace Super.Extensions;

// Implemented by the companion Diagnostics package. It counts in its ordinary activity callbacks, which
// no volume or level setting filters. The dispatcher decides when the run has nothing more to count.
internal interface IRunSummarySource : IWorkflowEventExtension
{
    /// <summary>False while the summary is off in the current settings. Read when the run binds them.</summary>
    bool Summarizes { get; }

    /// <summary>Called once for each part of a run, after every other event has left or failed.</summary>
    RunSummaryRecord? Summarize(ExtensionDispatchTrackingParticipant owner, RunEnd end);
}

/// <param name="Outcome">Null if no terminal workflow record arrived.</param>
/// <param name="Suspended">The host saved the workflow and released it.</param>
internal readonly record struct RunEnd(RunOutcome? Outcome, bool Suspended);

/// <param name="Record">For every sink that accepts records.</param>
/// <param name="Attributes">Filtered values for the job span.</param>
internal sealed record RunSummaryRecord(SinkEvent Record, IReadOnlyList<KeyValuePair<string, object>> Attributes);

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    private IRunSummarySource? _summarizer;
    private bool _paused;

    // Later settings can turn the summary on again. What it already counted then has a gap.
    private void SelectSummary(ExtensionRegistry registry)
    {
        _summarizer = registry.OfType<IRunSummarySource>().FirstOrDefault(static source => source.Summarizes);
        if (_summarizer == null && SummaryState != null) _paused = true;
    }

    /// <summary>
    /// Follow settings that arrive without a new registry, for example from Load Configuration in a self-hosted
    /// workflow. Its caller has no scope for them.
    /// </summary>
    private void BindSummary()
    {
        using var scope = new RuntimeScope(_runtime, _settings, dispatcher: this);
        SelectSummary(Extensions);
        _subscribed = WorkflowEvents.None;
        for (int i = 0; i < _listeners.Count; i++)
        {
            var (listener, kinds) = _listeners[i];
            if (listener is IRunSummarySource) _listeners[i] = (listener, kinds = Subscription(listener));
            _subscribed |= kinds;
        }
    }

    /// <summary>
    /// What the summary source has counted. It lives here, because one extension can serve several runs and a new
    /// binding must not lose what the run counted before it.
    /// </summary>
    internal object? SummaryState;

    /// <summary>Position among the tracked parts of a workflow that was suspended, starting at one.</summary>
    internal int Segment => _metadata?.Trace.Segment ?? 1;

    /// <summary>
    /// Records were lost before Super was attached, while its configuration was invalid or while the summary was off.
    /// </summary>
    internal bool MissedRecords => _dropped > 0 || _paused;

    internal RunContext? CurrentRun => SpanRun();
    internal DateTime? FirstEvent => _firstEvent;
    internal DateTime LastEvent => _lastEvent;
    internal int PendingFaults => _faults?.Count ?? 0;

    /// <summary>Whether the activity belongs to the implementation of another one instead of the workflow.</summary>
    internal bool IsInternal(string id)
    {
        // Ids of implementation children extend the Id of their owner. In code they only show the nesting.
        int dot = id.LastIndexOf('.');
        return dot > 0 && !IsCode && id[..dot] is var owner && owner != _root?.Id && EnsureMap().ContainsKey(owner);
    }

    /// <summary>The activity that contains this one in the definition. Null for the root.</summary>
    internal Activity? ParentOf(string id) => EnsureMap().TryGetValue(id, out var item) &&
        item.ParentId is { } parent && EnsureMap().TryGetValue(parent, out var owner) ? owner.Activity : null;

    // The summary reports what the sinks achieved. Give them the chance to finish first, within the time that
    // the final flush would have had. Only the job span and the summary itself are sent after the count.
    private RunSummaryRecord? Summarize(RunOutcome? outcome)
    {
        if (_summarizer is not { } source) return null;
        _summarizer = null;
        if (!Ready || Skip(source)) return null;
        RunSummaryRecord? summary = null;
        try
        {
            FinishBinding();
            Configuration?.Health.Sinks.Settle();
            summary = source.Summarize(this, new(outcome, _unloaded));
            Failures.RecordSuccess(source, nameof(IRunSummarySource.Summarize));
        }
        catch (Exception ex)
        {
            Failures.RecordFailure(source, nameof(IRunSummarySource.Summarize), null, ex, includeMessage: false);
        }
        return summary;
    }

    private void FinishBinding()
    {
        if (_run is not { } run) return;
        foreach (var extension in Extensions)
        {
            if (extension is not IBindingCleanup cleanup) continue;
            try { cleanup.Finish(run); }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                RunHealth.Warn("SUPER-D014", "Could not finish a workflow binding.");
            }
        }
    }

    private void SendSummary(RunOutcome? outcome)
    {
        var job = _jobSpan;
        _jobSpan = null;
        FinishMetrics(outcome);
        FinishLogs();
        // Its last record leaves first, so that the summary can count it.
        FinishAiUsage();
        var summary = Summarize(outcome);
        var usage = job == null ? null : ReadAiUsage();
        _usage = null;
        if (job != null)
        {
            SendSpan(summary == null && usage == null ? job : job with
            {
                Attributes = [.. job.Attributes, .. summary?.Attributes ?? [], .. usage?.ToAttributes() ?? []]
            });
            foreach (var sink in _spanSinks)
                if (!Skip(sink)) RequestFlush(sink, sink.FlushSpans);
        }
        if (summary != null) TryPublishRecord(summary.Record);
    }
}
