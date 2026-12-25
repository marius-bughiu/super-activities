using System.Activities;
using System.ComponentModel;
using System.Globalization;
using Super.Extensions;
using Super.Orchestrator;

namespace Super.Siem.Activities;

/// <summary>Connection settings shared by the activities that read events from Orchestrator.</summary>
public abstract class OrchestratorEventActivity : AsyncCodeActivity, ISuppressArgumentCapture
{
    internal const string ScopeDescription = "OAuth scope of the token. Required when the Robot supplies the token. With an Orchestrator URL the default is OR.Default, or PM.Audit.Read for the audit of an organization.";
    internal const string UrlDescription = "Set this to use an external application instead of the Robot, such as https://cloud.uipath.com/acme/ops/orchestrator_. The client ID and secret come from the Super.Orchestrator settings.";
    internal const string RawDescription = "Add the record as Orchestrator reports it, without sensitive names and job arguments. It can hold more personal data.";
    internal const string OrganizationDescription = "Only for the organization audit of a standalone installation: the name or ID of the organization.";
    internal const string FolderDescription = "Path, key or numeric ID of the folder with the jobs. Subfolders are not included.";
    private const string DefaultScope = "OR.Default", AuditScope = "PM.Audit.Read";

    private protected OrchestratorEventActivity() { }

    /// <summary>OAuth scope of the token. Required when the Robot supplies the token.</summary>
    [Description(ScopeDescription)]
    public InArgument<string>? Scope { get; set; } = new();

    /// <summary>Address of the tenant. Set it to use an external application instead of the Robot.</summary>
    [Description(UrlDescription)]
    public InArgument<string>? OrchestratorUrl { get; set; } = new();

    /// <summary>Whether each event also carries the record as Orchestrator reports it. Off by default.</summary>
    [Description(RawDescription)]
    public InArgument<bool>? IncludeRawRecord { get; set; } = new();

    /// <summary>Reads the inputs on the workflow thread and returns the work that needs none of them.</summary>
    private protected abstract Func<CancellationToken, Task<Action<AsyncCodeActivityContext>>> Prepare(AsyncCodeActivityContext context, CancellationToken cancellation);

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected sealed override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object state)
    {
        var stop = new CancellationTokenSource();
        context.UserState = stop;
        var work = Prepare(context, stop.Token);
        var completion = new TaskCompletionSource<Action<AsyncCodeActivityContext>>(state, TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            try { completion.TrySetResult(await work(stop.Token).ConfigureAwait(false)); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { completion.TrySetCanceled(stop.Token); }
            catch (Exception ex) { completion.TrySetException(ex); }
            callback(completion.Task);
        });
        return completion.Task;
    }

    /// <inheritdoc />
    protected sealed override void EndExecute(AsyncCodeActivityContext context, IAsyncResult result)
    {
        using var stop = (CancellationTokenSource)context.UserState;
        var task = (Task<Action<AsyncCodeActivityContext>>)result;
        if (task.IsCanceled) context.MarkCanceled();
        else task.GetAwaiter().GetResult()(context);
    }

    /// <inheritdoc />
    protected sealed override void Cancel(AsyncCodeActivityContext context) => ((CancellationTokenSource)context.UserState).Cancel();

    /// <summary>The client for the events. A Robot looks up its address meanwhile.</summary>
    private protected Task<OrchestratorClient> Connect(AsyncCodeActivityContext context, OrchestratorEventSource source, CancellationToken cancellation)
    {
        var (scope, url) = (Text(Scope, context), Text(OrchestratorUrl, context));
        bool organization = source is OrchestratorEventSource.OrganizationAudit or OrchestratorEventSource.UnifiedOrganizationAudit;
        if (url != null) return Task.FromResult(Application(context, url, scope ?? (organization ? AuditScope : DefaultScope)));
        if (organization) throw new ArgumentException($"'{DisplayName}' needs an Orchestrator URL and an external application for the audit of an organization.");
        return Robot(context, scope, cancellation);
    }

    /// <summary>The client for the checkpoint, which can need other rights than the events.</summary>
    private protected Task<OrchestratorClient> ConnectStore(AsyncCodeActivityContext context, string? scope, CancellationToken cancellation) =>
        scope == null && Text(OrchestratorUrl, context) is { } url ? Task.FromResult(Application(context, url, DefaultScope))
            : Robot(context, scope ?? Text(Scope, context), cancellation);

    private Task<OrchestratorClient> Robot(ActivityContext context, string? scope, CancellationToken cancellation) => scope == null
        ? throw new ArgumentException($"'{DisplayName}' needs a scope for the token of the Robot, or an Orchestrator URL and an external application.")
        : SuperExtensions.OrchestratorForRunAsync(context, scope, cancellation);

    private OrchestratorClient Application(ActivityContext context, string url, string scope)
    {
        OrchestratorDeployment deployment;
        try { deployment = OrchestratorDeployment.FromAddress(url); }
        catch (ArgumentException) { throw new ArgumentException($"'{DisplayName}' needs the HTTPS address of a tenant as the Orchestrator URL."); }
        return SuperExtensions.OrchestratorWithExternalApplicationForRun(context, deployment, scope);
    }

    /// <summary>Maps the records of this source. Read the policy here, because a worker must not touch the workflow.</summary>
    private protected Func<OrchestratorEventList, OrchestratorRecords> Mapper(ActivityContext context, OrchestratorEventSource source)
    {
        var (policy, settings, raw) = (ValueRedaction.ForRun(context), SuperExtensions.SettingsForRun(context) as RunConfiguration, IncludeRawRecord?.Get(context) == true);
        return list => new(source, list, policy, settings, raw);
    }

    private protected static OrchestratorEventList Open(OrchestratorClient client, OrchestratorEventSource source, OrchestratorFolder? folder, string? organization) => source switch
    {
        OrchestratorEventSource.TenantAudit => client.TenantAudit(),
        OrchestratorEventSource.OrganizationAudit => client.OrganizationAudit(organization),
        OrchestratorEventSource.UnifiedOrganizationAudit => client.UnifiedOrganizationAudit(),
        _ => client.JobEvents(folder!)
    };

    private protected OrchestratorFolder Folder(string? text, string purpose)
    {
        try
        {
            if (text == null) throw new ArgumentException();
            return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? OrchestratorFolder.ById(id)
                : Guid.TryParse(text, out var key) ? OrchestratorFolder.ByKey(key)
                : OrchestratorFolder.ByPath(text, encoded: text.Any(character => character > 126));
        }
        catch (ArgumentException) { throw new ArgumentException($"'{DisplayName}' needs the path, key or ID of the folder {purpose}."); }
    }

    private protected static string? Text(InArgument<string>? argument, ActivityContext context) =>
        argument?.Get(context)?.Trim() is { Length: > 0 } text ? text : null;

    // An argument without an expression has the default value, which is no useful time.
    private protected static DateTimeOffset? Time(InArgument<DateTimeOffset>? argument, ActivityContext context) =>
        argument?.Get(context) is { } time && time != default ? OrchestratorClient.Seconds(time) : null;
}
