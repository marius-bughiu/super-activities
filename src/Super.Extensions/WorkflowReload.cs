using System.Activities.Hosting;
using System.Activities.Persistence;
using System.Transactions;
using System.Xml.Linq;

namespace Super.Extensions;

/// <summary>Remember only whether Super Initialize ran. A resumed job supplies its own services.</summary>
internal sealed class WorkflowReload(ExtensionDispatchTrackingParticipant owner) : PersistenceIOParticipant(false, false)
{
    private static readonly XName Initialized = XName.Get("Initialized", "urn:super:extensions:v1");
    private bool _previouslyBound;
    internal bool Unloading { get; set; }

    // WorkflowApplication tracks Unloaded before the store writes. A failed write can leave
    // this same instance running. Wait for the store and, if present, its transaction.
    protected override void EndOnSave(IAsyncResult result)
    {
        base.EndOnSave(result);
        if (!Unloading) return;
        Unloading = false;
        if (Transaction.Current is { } transaction)
        {
            transaction.TransactionCompleted += (_, args) =>
            {
                if (args.Transaction?.TransactionInformation.Status == TransactionStatus.Committed)
                    owner.Dispose();
            };
        }
        else owner.Dispose();
    }

    protected override void Abort() => Unloading = false;

    protected override void CollectValues(out IDictionary<XName, object> readWriteValues,
        out IDictionary<XName, object> writeOnlyValues)
    {
        // Avoid adding data to unrelated host workflows. Preserve a successful bind through
        // a temporary reload failure so that a later execution can try again.
        readWriteValues = owner.Initialized || _previouslyBound
            ? new Dictionary<XName, object> { [Initialized] = true }
            : null!;
        writeOnlyValues = null!;
    }

    protected override void PublishValues(IDictionary<XName, object> readWriteValues)
    {
        // CoreWF publishes after SetInstance but before the host resumes a bookmark. A definition
        // can contain Super Initialize in a branch the workflow has never actually executed.
        _previouslyBound = readWriteValues.TryGetValue(Initialized, out var saved) && saved is true;
        if (_previouslyBound && !owner.Initialized) SuperAttacher.Resume(owner, GetExtension);
    }

    // WorkflowInstanceProxy has no public service lookup. Only the reload path needs these
    // two read-only lookups. Resume contains failures and never adopts another job's services.
    private object? GetExtension(Type type)
    {
        const string step = "read the resumed workflow's extensions";
        const string fieldName = "WorkflowInstanceProxy._instance";
        const string methodName = "WorkflowInstance.GetExtension";
        string member = fieldName;
        try
        {
            var resolver = LiveExecutionHook.Resolver;
            var field = resolver.FindField(typeof(WorkflowInstanceProxy), "_instance");
            if (owner.Instance is not { } proxy || field?.GetValue(proxy) is not WorkflowInstance host)
                throw new SuperAttachException(step, member, $"{member} did not provide a workflow instance.");

            member = methodName;
            var method = resolver.FindMethod(typeof(WorkflowInstance), "GetExtension");
            if (method is not { IsGenericMethodDefinition: true } || method.GetParameters().Length != 0 ||
                method.GetGenericArguments() is not [var result] || method.ReturnType != result)
                throw new SuperAttachException(step, member, $"{member} must be a parameterless generic lookup.");
            return method.MakeGenericMethod(type).Invoke(host, null);
        }
        catch (Exception ex) when (ex is not SuperAttachException)
        {
            ExceptionGuard.ThrowIfFatal(ex);
            throw new SuperAttachException(step, member, $"{member} could not be read.", ExceptionGuard.Unwrap(ex));
        }
    }
}
