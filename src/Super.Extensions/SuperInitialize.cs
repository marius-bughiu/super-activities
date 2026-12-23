using System.Activities;
using System.ComponentModel;
using System.Security;

namespace Super.Extensions;

/// <summary>
/// Place first in each entry point or immediately after Load Configuration in the same
/// Sequence to read project settings, select declared extensions and
/// attach a tracking dispatcher. It observes records delivered for activities it can match in
/// this instance. The runtime can prepare the tracking participant before the first activity runs.
/// Repeating Super Initialize keeps the original dispatcher and registry after a successful
/// attach. After a failed attach the next call retries. Separate instances need their own dispatcher.
/// </summary>
[DisplayName(DefaultDisplayName)]
[Description("Starts workflow tracking for the project's extensions. Place it first or immediately after Load Configuration.")]
public sealed class SuperInitialize : CodeActivity, ISuppressArgumentCapture
{
    internal const string DefaultDisplayName = "Super Initialize";

    /// <summary>Original activity label retained for compatibility with 1.0.1 callers.</summary>
    public const string MagicLabel = "Step right up — this is where the magic starts.";

    internal const string RobotNameDescription = "Optional Robot name shared with extensions for this workflow run.";
    internal const string FolderNameDescription = "Optional Orchestrator folder name shared with extensions for this run.";
    internal const string TenantNameDescription = "Optional tenant name shared with extensions for this workflow run.";
    internal const string OrganizationIdDescription = "Optional organization ID shared with extensions for this workflow run.";
    internal const string ConfigurationDescription = "Optional text values keyed by setting or asset name. " +
        "Use Credentials for secrets.";
    internal const string CredentialsDescription = "Optional SecureString values keyed by setting or asset name. " +
        "Bind a workflow variable and keep secrets out of XAML.";
    internal const string TraceParentDescription = "Optional W3C traceparent of the caller, such as 00-<trace ID>-<span ID>-01. " +
        "The job continues that trace. Blank uses the in_TraceParent argument, then the TRACEPARENT variable.";
    internal const string TraceStateDescription = "Optional W3C tracestate that belongs to Trace parent. It is ignored without one.";
    internal const string AdditionalEventsDescription = "Select the event categories your project extensions need. " +
        "The workflow sets up tracking before the first activity runs.";

    /// <summary>Creates a Super Initialize activity with no optional labels or additional events.</summary>
    public SuperInitialize()
    {
        DisplayName = DefaultDisplayName;
    }

    /// <summary>Optional Robot name supplied by this workflow for its extensions.</summary>
    [Description(RobotNameDescription)]
    public InArgument<string>? RobotName { get; set; }

    /// <summary>Optional folder name supplied by this workflow for its extensions.</summary>
    [Description(FolderNameDescription)]
    public InArgument<string>? FolderName { get; set; }

    /// <summary>Optional tenant name supplied by this workflow for its extensions.</summary>
    [Description(TenantNameDescription)]
    public InArgument<string>? TenantName { get; set; }

    /// <summary>Optional organization ID supplied by this workflow for its extensions.</summary>
    [Description(OrganizationIdDescription)]
    public InArgument<string>? OrganizationId { get; set; }

    /// <summary>Optional non-secret settings or named asset values supplied by the workflow.</summary>
    [Description(ConfigurationDescription)]
    public InArgument<Dictionary<string, string>>? Configuration { get; set; }

    /// <summary>Optional credentials supplied by the workflow, keyed by setting or asset name.</summary>
    [Description(CredentialsDescription)]
    public InArgument<Dictionary<string, SecureString>>? Credentials { get; set; }

    /// <summary>Optional W3C traceparent of the caller, whose trace this job continues.</summary>
    [Description(TraceParentDescription)]
    public InArgument<string>? TraceParent { get; set; }

    /// <summary>Optional W3C tracestate that arrived with <see cref="TraceParent"/>.</summary>
    [Description(TraceStateDescription)]
    public InArgument<string>? TraceState { get; set; }

    /// <summary>
    /// Additional record categories needed by project extensions. CoreWF builds the profile before
    /// execution, so this must be a literal on the workflow definition.
    /// </summary>
    [Description(AdditionalEventsDescription)]
    [DefaultValue(WorkflowEvents.None)]
    public WorkflowEvents AdditionalEvents { get; set; }

    /// <summary>Registers workflow tracking before execution when supported by the host.</summary>
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        try { RegisterProvider(metadata); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Hosts that lack the provider API still get the guarded compatibility path in Execute.
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void RegisterProvider(CodeActivityMetadata metadata)
    {
        metadata.AddDefaultExtensionProvider(static () => new ExtensionDispatchTrackingParticipant());
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <summary>Initializes the workflow's selected extensions with optional settings, credentials and job labels.</summary>
    /// <remarks>
    /// The fallback uses CoreWF internals that a Robot update can change. If attachment fails, the workflow
    /// continues without extensions and one warning is logged, unless the project setting "Fail the job if
    /// Super can't attach" is on: then this throws a <see cref="SuperAttachException"/>, which a Try Catch
    /// around Super Initialize can handle. The outcome is kept in <see cref="SuperExtensions.GetAttachStatus"/>.
    /// </remarks>
    protected override void Execute(CodeActivityContext context)
    {
        static string? Read(CodeActivityContext ctx, InArgument<string>? argument)
        {
            var value = argument?.Get(ctx);
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        var labels = new RunLabels(Read(context, RobotName), Read(context, FolderName),
            Read(context, TenantName), Read(context, OrganizationId));
        Bind(context, labels, Configuration?.Get(context), Credentials?.Get(context),
            new(Read(context, TraceParent), Read(context, TraceState)));
    }

    internal static void Bind(CodeActivityContext context, RunLabels labels,
        Dictionary<string, string>? configuration = null, Dictionary<string, SecureString>? credentials = null,
        TraceInputs trace = default)
    {
        ThrowIfRequested(SuperAttacher.Attach(context, labels, configuration, credentials, trace));
    }

    internal static void ThrowIfRequested((SuperAttachStatus Status, Exception? Error, bool FailJob) result)
    {
        var (status, error, failJob) = result;
        if (failJob)
        {
            throw new SuperAttachException(
                status.Step ?? "attach",
                status.Member,
                $"Super could not attach to this workflow. Could not {status.Step}: {status.Reason}",
                error);
        }
    }
}
