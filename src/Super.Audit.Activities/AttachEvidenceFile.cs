using System.Activities;
using System.ComponentModel;
using System.Text.RegularExpressions;
using Super.Extensions;

namespace Super.Audit.Activities;

/// <summary>Stores a copy of a file next to the audit trail and records its SHA-256 in the chain of the job.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Stores a copy of a file next to the audit trail and records its SHA-256, its size and its name in the chain of the job.")]
public sealed class AttachEvidenceFile : AsyncCodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Attach Evidence File";
    internal const string FilePathDescription = "File to keep, such as a report, a screenshot or an export. At most 4 GiB. The storage gets a complete copy, which nobody may be able to delete before the end of its retention.";
    internal const string LabelDescription = "What this file shows, such as Signed approval. At most 200 characters. The record keeps this text, so leave out personal data.";
    internal const string ContentTypeDescription = "Media type for the record, such as application/pdf.";
    internal const string RequireRecordDescription = "Fail this step if the audit trail is off or does not take the file. Off by default, so that missing evidence does not stop the job.";
    internal const string AttachedDescription = "True when the record is in the local folder of the audit trail and the file is in the storage or waits in that folder. Its delivery can still fail.";
    internal const string Sha256Description = "SHA-256 of the stored copy as 64 hexadecimal digits. Empty when Attached is False.";

    /// <summary>Creates an Attach Evidence File activity.</summary>
    public AttachEvidenceFile() => DisplayName = DefaultDisplayName;

    /// <summary>File to keep, at most 4 GiB. The storage gets a complete copy.</summary>
    [RequiredArgument]
    [Description(FilePathDescription)]
    public InArgument<string> FilePath { get; set; } = new();

    /// <summary>What this file shows. The record keeps this text.</summary>
    [RequiredArgument]
    [Description(LabelDescription)]
    public InArgument<string> Label { get; set; } = new();

    /// <summary>ID of the control in your own list, such as FIN-012.</summary>
    [Description(SealEvidence.ControlIdDescription)]
    public InArgument<string>? ControlId { get; set; }

    /// <summary>Media type for the record, such as application/pdf.</summary>
    [Description(ContentTypeDescription)]
    public InArgument<string>? ContentType { get; set; }

    /// <summary>Whether this step fails if the audit trail does not take the evidence.</summary>
    [Description(RequireRecordDescription)]
    public bool RequireRecord { get; set; }

    /// <summary>True when the audit trail has the record and the file on this machine or in its storage.</summary>
    [Description(AttachedDescription)]
    public OutArgument<bool>? Attached { get; set; } = new();

    /// <summary>SHA-256 of the stored copy as 64 hexadecimal digits.</summary>
    [Description(Sha256Description)]
    public OutArgument<string>? Sha256 { get; set; } = new();

    /// <summary>Shares the workflow's configuration state with Super Initialize.</summary>
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object state)
    {
        string path = FilePath.Get(context) is { } text && !string.IsNullOrWhiteSpace(text) ? Path.GetFullPath(text)
            : throw new ArgumentException("File path needs the path of a file.");
        string label = Evidence.Text(Label.Get(context), nameof(Label), Evidence.MaxLabel);
        string? control = Evidence.Optional(ControlId?.Get(context), "Control ID", Evidence.MaxControl);
        string? type = Evidence.Optional(ContentType?.Get(context), "Content type", 127);
        if (type != null && !Regex.IsMatch(type, @"\A[A-Za-z0-9][A-Za-z0-9!#$&^_.+-]*/[A-Za-z0-9][A-Za-z0-9!#$&^_.+-]*\z"))
            throw new ArgumentException("Content type needs a media type such as application/pdf.");
        var evidence = AuditTrailExtension.Open(context, this, SecurityRecord.EvidenceAttached, label, control);
        var stop = new CancellationTokenSource();
        context.UserState = stop;
        var completion = new TaskCompletionSource<string?>(state, TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            try { completion.TrySetResult(evidence == null ? null : await evidence.AttachAsync(path, type, stop.Token).ConfigureAwait(false)); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { completion.TrySetCanceled(stop.Token); }
            catch (Exception ex) { completion.TrySetException(ex); }
            callback(completion.Task);
        });
        return completion.Task;
    }

    /// <summary>Returns the digest.</summary>
    /// <exception cref="InvalidOperationException">The trail does not have the file and <see cref="RequireRecord"/> is on.</exception>
    protected override void EndExecute(AsyncCodeActivityContext context, IAsyncResult result)
    {
        using var stop = (CancellationTokenSource)context.UserState;
        var task = (Task<string?>)result;
        if (task.IsCanceled)
        {
            context.MarkCanceled();
            return;
        }
        string? digest = task.GetAwaiter().GetResult();
        Attached?.Set(context, digest != null);
        Sha256?.Set(context, digest ?? "");
        if (RequireRecord && digest == null)
            throw new InvalidOperationException("The audit trail did not take the file. Check Super Initialize, the settings of the audit trail and the free disk space.");
    }

    /// <inheritdoc />
    protected override void Cancel(AsyncCodeActivityContext context) => ((CancellationTokenSource)context.UserState).Cancel();
}
