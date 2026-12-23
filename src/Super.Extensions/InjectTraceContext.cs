using System.Activities;
using System.Collections;
using System.ComponentModel;

namespace Super.Extensions;

/// <summary>Names under which <see cref="InjectTraceContext"/> adds the trace context.</summary>
public enum TraceContextKeys
{
    /// <summary><c>traceparent</c> and <c>tracestate</c>, for HTTP headers and queue items.</summary>
    Message,
    /// <summary><c>in_TraceParent</c> and <c>in_TraceState</c>, which Super Initialize reads in the started process.</summary>
    JobArguments,
}

/// <summary>Adds the W3C trace context of this job to HTTP headers, a queue item or job arguments.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Adds the W3C trace context of this job to a dictionary of HTTP headers, queue item values or job arguments.")]
public sealed class InjectTraceContext : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Inject Trace Context";
    internal const string TargetDescription = "The dictionary to change, with String keys and String or Object values. " +
        "Create it before this step and pass it to the HTTP, queue or job activity afterwards.";
    internal const string KeysDescription = "Message adds traceparent and tracestate for HTTP headers and queue items. " +
        "Job arguments adds in_TraceParent and in_TraceState for a process that declares these arguments.";
    internal const string OverwriteDescription = "Replace a trace context that is already in the dictionary. By default it stays unchanged.";
    internal const string InjectedDescription = "True if the dictionary now has the context of this job.";

    /// <summary>Creates an activity that keeps an existing context.</summary>
    public InjectTraceContext() => DisplayName = DefaultDisplayName;

    /// <summary>A dictionary with String keys that accepts String values.</summary>
    [RequiredArgument]
    [Description(TargetDescription)]
    public InArgument<IDictionary>? Target { get; set; }

    /// <summary>Which names to use.</summary>
    [Description(KeysDescription)]
    public TraceContextKeys Keys { get; set; }

    /// <summary>Whether to replace an existing trace context. The default is false.</summary>
    [Description(OverwriteDescription)]
    public bool Overwrite { get; set; }

    /// <summary>True if the dictionary now has the context of this job.</summary>
    [Description(InjectedDescription)]
    public OutArgument<bool>? Injected { get; set; } = new();

    /// <summary>Shares the workflow's configuration state with Super Initialize.</summary>
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <summary>Changes the dictionary or leaves it as it is. Trace problems never fail the job.</summary>
    protected override void Execute(CodeActivityContext context)
    {
        bool injected = false;
        if (TraceContextSource.DispatcherFor(context, DefaultDisplayName) is { } dispatcher)
        {
            var current = dispatcher.TraceContextFor(context.WorkflowInstanceId);
            try { injected = Inject(Target?.Get(context), current); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or InvalidCastException)
            {
                SuperExtensions.LogDiagnostic(context, TraceContextSource.DiagnosticCode,
                    "Inject Trace Context needs a dictionary with String keys that accepts String values. It changed nothing.");
            }
        }
        Injected?.Set(context, injected);
    }

    private bool Inject(IDictionary? target, TraceContext current)
    {
        // A dictionary of fixed size would take the new parent and then fail to give up the old state.
        if (target == null || target.IsReadOnly || target.IsFixedSize) throw new ArgumentException(null, nameof(target));
        var (parent, state) = Keys == TraceContextKeys.JobArguments
            ? (TraceContextSource.ParentArgument, TraceContextSource.StateArgument)
            : (TraceContext.TraceParentKey, TraceContext.TraceStateKey);
        // Header names ignore case. A second spelling would send two contexts.
        var existing = target.Keys.OfType<string>().Where(key =>
            key.Equals(parent, StringComparison.OrdinalIgnoreCase) || key.Equals(state, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (existing.Length > 0 && !Overwrite) return false;

        // The dictionary checks the types of the first entry before it changes anything.
        target[parent] = current.TraceParent;
        foreach (var key in existing) target.Remove(key);
        target[parent] = current.TraceParent;
        if (current.TraceState is { } value && (Keys == TraceContextKeys.JobArguments || target is IDictionary<string, string> || FitsQueue(value)))
            target[state] = value;
        return true;
    }

    // UiPath documents that text arguments of Add Queue Item cannot contain these characters. The caller chose this
    // text, so it must not stop the dispatcher. A link works without it. Only queue items have Object values.
    private static bool FitsQueue(string state) => state.IndexOfAny(['[', '"']) < 0;
}
