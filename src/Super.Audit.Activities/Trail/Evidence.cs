using Super.Extensions;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Audit.Activities;

/// <summary>One piece of evidence of a workflow step on its way into the chain of the run.</summary>
internal sealed class Evidence(ExtensionDispatchTrackingParticipant owner, SecurityRecord record, Guid id, Func<SecurityRecord, bool> offer,
    EvidenceFiles files, Action<string, TraceEventType> warn, Action<string, TraceEventType> warnDelivery)
{
    internal const int MaxValues = 25, MaxLabel = 200, MaxControl = 100;

    /// <summary>Add the hashes of the values. True if the trail has the record and every value has a hash.</summary>
    internal bool Seal(IReadOnlyCollection<KeyValuePair<string, object?>> inputs, IReadOnlyCollection<KeyValuePair<string, object?>> outputs)
    {
        try
        {
            bool complete = record.SealValues(inputs, outputs);
            if (!complete) warn("Seal Evidence recorded a value without a hash. It needs a redaction policy with the mode hmac and its key, and values with a text of their own.", TraceEventType.Warning);
            return Offer() && complete;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return NotRecorded(); }
    }

    /// <summary>Copy a file, record its digest and send it to the stores. Returns the digest, or null if nothing was recorded.</summary>
    internal async Task<string?> AttachAsync(string path, string? contentType, CancellationToken cancellation)
    {
        // A missing or locked file is a mistake of the workflow and an exception. Only problems of the trail are not.
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, useAsync: true);
        if (source.Length > EvidenceFiles.MaxFile) throw new ArgumentException("Attach Evidence File accepts files up to 4 GiB.");
        string name, digest;
        try
        {
            (name, long length, byte[] sha256) = await files.AddAsync(source, id, cancellation).ConfigureAwait(false);
            digest = Convert.ToHexString(sha256).ToLowerInvariant();
            record.AttachFile(name, Path.GetFileName(path), digest, length, contentType);
            if (!Offer())
            {
                files.Discard(name);
                return null;
            }
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex) && !cancellation.IsCancellationRequested)
        {
            NotRecorded();
            return null;
        }
        bool delivered = false;
        try { delivered = await files.DeliverAsync(name, cancellation).ConfigureAwait(false); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex) && !cancellation.IsCancellationRequested) { }
        if (!delivered) warnDelivery(AuditTrailExtension.Undelivered, TraceEventType.Warning);
        return digest;
    }

    private bool Offer()
    {
        using var scope = new RuntimeScope(owner.Configuration?.Runtime, owner.Configuration, dispatcher: owner);
        return offer(record) || NotRecorded();
    }

    private bool NotRecorded()
    {
        // The error can contain a path.
        warn("The audit trail did not take the evidence of a step. Check the free disk space and the limits of its local folder.", TraceEventType.Warning);
        return false;
    }

    internal static string Text(string? text, string what, int most) =>
        text?.Trim() is { Length: > 0 } value && value.Length <= most ? value : throw new ArgumentException($"{what} needs 1 to {most} characters.");

    internal static string? Optional(string? text, string what, int most) => string.IsNullOrWhiteSpace(text) ? null : Text(text, what, most);
}
