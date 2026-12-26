using Super.Extensions;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Audit.Activities;

/// <summary>One piece of evidence of a workflow step on its way into the chain of the run.</summary>
internal sealed class Evidence(ExtensionDispatchTrackingParticipant owner, SecurityRecord record, Guid id, Func<SecurityRecord, bool> offer,
    Func<SecurityRecord, bool?> confirm, EvidenceFiles files, Action<string, TraceEventType> warn, Action<string, TraceEventType> warnDelivery)
{
    internal const int MaxValues = 25, MaxLabel = 200, MaxControl = 100;

    /// <summary>Add the hashes of the values. True if the trail has the record and every value has a hash.</summary>
    internal bool Seal(IReadOnlyCollection<KeyValuePair<string, object?>> inputs, IReadOnlyCollection<KeyValuePair<string, object?>> outputs)
    {
        try
        {
            bool complete = record.SealValues(inputs, outputs);
            if (!complete) warn("Seal Evidence recorded a value without a hash. It needs a redaction policy with the mode hmac and its key, and values with a text of their own, up to 1,000,000 characters and without a secret.", TraceEventType.Warning);
            using var scope = Scope();
            return (offer(record) || NotRecorded()) && complete;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return NotRecorded(); }
    }

    /// <summary>Copy a file, record its digest and send it to the stores. Returns the digest, or null if nothing was recorded.</summary>
    internal async Task<string?> AttachAsync(string path, string? contentType, CancellationToken cancellation)
    {
        // A missing or locked file is a mistake of the workflow and an exception. Only problems of the trail are not.
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, useAsync: true);
        if (await files.AddAsync(source, id, cancellation).ConfigureAwait(false) is not { } file)
        {
            NotRecorded();
            return null;
        }
        // While the copy is open, no other run can send it. It must have its record first.
        using (file.Content)
        {
            string digest = Convert.ToHexString(file.Sha256).ToLowerInvariant();
            if (Record(file, Path.GetFileName(path), digest, contentType) is var recorded && recorded != true)
            {
                // Without an answer the record can still come, and then the file must not be missing. A later run sends it.
                if (recorded == false) files.Discard(file);
                NotRecorded();
                return null;
            }
            bool delivered = false;
            try { delivered = await files.DeliverAsync(file, cancellation).ConfigureAwait(false); }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex) && !cancellation.IsCancellationRequested) { }
            if (!delivered) warnDelivery(AuditTrailExtension.Undelivered, TraceEventType.Warning);
            return digest;
        }
    }

    private bool? Record(EvidenceFile file, string source, string digest, string? contentType)
    {
        try
        {
            record.AttachFile(file.Name, source, digest, file.Length, contentType);
            using var scope = Scope();
            return confirm(record);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return false; }
    }

    private RuntimeScope Scope() => new(owner.Configuration?.Runtime, owner.Configuration, dispatcher: owner);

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
