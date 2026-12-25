using System.Activities.Hosting;
using System.Activities.Persistence;
using System.Transactions;
using System.Xml.Linq;

namespace Super.Extensions;

/// <summary>
/// Remember that Super was attached and the place in the trace. Only a Boolean, a number, trace IDs and
/// AI totals with the names of reported budgets are saved, so the state holds no telemetry object, setting or
/// credential. A resumed job supplies its own services.
/// </summary>
internal sealed class WorkflowReload(ExtensionDispatchTrackingParticipant owner) : PersistenceIOParticipant(false, false)
{
    private const string Namespace = "urn:super:extensions:v1";
    private static readonly XName Initialized = XName.Get("Initialized", Namespace);
    private static readonly XName Segment = XName.Get("Segment", Namespace);
    private static readonly XName Span = XName.Get("TraceParent", Namespace);
    private static readonly XName OpenSpans = XName.Get("OpenSpans", Namespace);
    private static readonly XName Caller = XName.Get("CallerTraceParent", Namespace);
    private static readonly XName AiUsage = XName.Get("AiUsage", Namespace);
    private bool _previouslyBound;
    private SavedSegment? _loaded;
    private TimeSpan _saveTimeout = TimeSpan.MaxValue;
    internal bool Unloading { get; set; }

    protected override IAsyncResult BeginOnSave(IDictionary<XName, object> readWriteValues,
        IDictionary<XName, object> writeOnlyValues, TimeSpan timeout, AsyncCallback callback, object state)
    {
        _saveTimeout = timeout;
        return base.BeginOnSave(readWriteValues, writeOnlyValues, timeout, callback, state);
    }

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
                    owner.Unload(HostShare(_saveTimeout));
            };
        }
        else owner.Unload(HostShare(_saveTimeout));
    }

    // The host fails the workflow if a save takes too long. Leave the store and the host's own work half of the time.
    internal static TimeSpan HostShare(TimeSpan timeout) => timeout / 2;

    protected override void Abort() => Unloading = false;

    protected override void CollectValues(out IDictionary<XName, object> readWriteValues,
        out IDictionary<XName, object> writeOnlyValues)
    {
        // Avoid adding data to unrelated host workflows. Preserve a successful bind through
        // a temporary reload failure so that a later execution can try again.
        readWriteValues = null!;
        writeOnlyValues = null!;
        bool bound = owner.Initialized || _previouslyBound;
        // A host with its own extensions needs no Super Initialize. This part can also be one that nobody tracks.
        var saved = owner.Initialized || !_previouslyBound && owner.HostOnly ? owner.SaveSegment() : _loaded;
        if (!bound && saved == null) return;
        readWriteValues = new Dictionary<XName, object>();
        if (bound) readWriteValues[Initialized] = true;
        if (owner.SaveAiUsage() is { } usage) readWriteValues[AiUsage] = usage;
        if (saved is not { Span: { } span } segment) return;
        readWriteValues[Segment] = segment.Ordinal;
        readWriteValues[Span] = span.TraceParent;
        // The caller's trace state can hold vendor data, so it stays out of the store.
        if (segment.Caller is { } caller) readWriteValues[Caller] = caller.TraceParent;
        if (segment.OpenSpans is { } open) readWriteValues[OpenSpans] = open;
    }

    protected override void PublishValues(IDictionary<XName, object> readWriteValues)
    {
        // CoreWF publishes after SetInstance but before the host resumes a bookmark. A definition
        // can contain Super Initialize in a branch the workflow has never actually executed.
        _previouslyBound = readWriteValues.TryGetValue(Initialized, out var saved) && saved is true;
        owner.Reloaded = true;
        owner.EarlierAiUsage = readWriteValues.TryGetValue(AiUsage, out var usage) ? usage as string : null;
        bool counted = readWriteValues.TryGetValue(Segment, out var number);
        if (!_previouslyBound && !counted || owner.Initialized) return;
        int ordinal = number is > 0 and < int.MaxValue ? (int)number : 1;
        _loaded = new(ordinal, Read(Span), Read(Caller)) { OpenSpans = readWriteValues.TryGetValue(OpenSpans, out var open) ? open as string : null };
        if (_previouslyBound && owner.MayResume()) SuperAttacher.Resume(owner, GetExtension, _loaded);
        // The workflow can still run Super Initialize, also after a resume that failed.
        if (!owner.Initialized) owner.Continue(_loaded);

        TraceContext? Read(XName name) => readWriteValues.TryGetValue(name, out var text) &&
            TraceContext.TryParse(text as string, null, out var context, out _) ? context : null;
    }

    // WorkflowInstanceProxy has no public service lookup. Only the reload path needs these
    // two read-only lookups. Resume contains failures and never adopts another job's services.
    internal object? GetExtension(Type type)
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
