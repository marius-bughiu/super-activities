namespace Super.Extensions;

/// <summary>
/// Accepts a versioned, filtered record from a registered producer such as Job Provenance, and the
/// filtered events of <see cref="SuperCode.Track"/>, which have no <c>Record</c> property.
/// Implement on the sink extension, alongside its normal activity callbacks.
/// </summary>
public interface IRunRecordSink
{
    /// <summary>
    /// Submit the snapshot to <see cref="SinkPipeline.TryEnqueueExplicit"/> on the active run.
    /// The callback must not perform network I/O or block on a flush.
    /// </summary>
    void EnqueueRecord(SinkEvent record);

    /// <summary>
    /// Return true if the sink accepted this request, without waiting for delivery.
    /// Legacy implementations signal acceptance by returning normally from
    /// <see cref="EnqueueRecord"/>. Override this method when a sink can decline silently.
    /// </summary>
    bool TryEnqueueRecord(SinkEvent record)
    {
        EnqueueRecord(record);
        return true;
    }
}

// The dispatcher owns the session even when a host reuses its stateless registration.
// This internal contract is specific to the companion Audit package. It is not a
// general-purpose way to access unfiltered executor metadata.
internal interface IProvenanceSource : IActivityExtension
{
    IProvenanceSession Start(ExtensionDispatchTrackingParticipant owner, RunContext run,
        JobInformation job, string? directory);
}

internal interface IProvenanceSession : IDisposable
{
    void Drain();
}

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    private IProvenanceSession? _provenance;
    internal IProvenanceSession? Provenance => Ready ? _provenance : null;

    internal void StartProvenance(string? directory)
    {
        if (_provenance != null || Extensions.Provenance is not { } source ||
            !Ready || Skip(source) || _run == null || _metadata == null) return;
        try
        {
            _provenance = source.Start(this, _run, _metadata.Job, directory);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // File errors can include the cache path, account name or project text.
            RunHealth.Warn("SUPER-D014", "Could not collect job provenance.");
        }
    }

    private void DrainProvenance()
    {
        if (_provenance == null) return;
        try { _provenance.Drain(); }
        catch (Exception ex)
        {
            EndProvenance();
            Failures.RecordFailure(Extensions.Provenance!, "Job provenance", null, ex);
        }
    }

    private void EndProvenance()
    {
        var session = Interlocked.Exchange(ref _provenance, null);
        if (session == null) return;
        try { session.Dispose(); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            RunHealth.Warn("SUPER-D014", "Could not close the job provenance collector.");
        }
    }

    internal void PublishRecord(SinkEvent record) => TryPublishRecord(record);

    /// <summary>Report whether a registered sink accepted the record, or whether every one of them did.</summary>
    internal bool TryPublishRecord(SinkEvent record, bool everySink = false, bool requireRecord = true)
    {
        // Every producer of a record passes here, so this is where each record gets the policy of its run.
        if (!Ready || Policy.Redaction.Prepare(PolicyFields.Stamp(record, _run?.Policy ?? _metadata?.Policy)) is not { } prepared ||
            requireRecord && !prepared.Properties.ContainsKey("Record")) return false;
        bool submitted = false, declined = false;
        // The Get Job Provenance activity can publish an explicit drift event
        // outside a tracking callback. Queue accounting still belongs to this run. A sink that sends
        // a coded event itself must not start another record inside the current one.
        using var scope = new RuntimeScope(_runtime, _settings, dispatcher: this);
        foreach (var extension in Extensions)
        {
            if (ExtensionDiscovery.Unwrap(extension) is not IRunRecordSink sink) continue;
            if (Skip(extension))
            {
                // A sink that was turned off after failures is still one that the run expected to use.
                declined |= Failures.IsDisabled(extension);
                continue;
            }
            try
            {
                if (sink.TryEnqueueRecord(prepared)) submitted = true;
                else declined = true;
                Failures.RecordSuccess(extension, nameof(IRunRecordSink.EnqueueRecord));
            }
            catch (Exception ex)
            {
                declined = true;
                Failures.RecordFailure(extension, nameof(IRunRecordSink.EnqueueRecord), null, ex);
            }
        }
        return submitted && !(everySink && declined);
    }
}
