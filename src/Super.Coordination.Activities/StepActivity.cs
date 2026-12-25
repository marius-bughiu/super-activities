using System.Activities;
using System.ComponentModel;
using System.Net;
using System.Security;
using Super.Shared;

namespace Super.Coordination.Activities;

/// <summary>Server and key settings shared by the activities that read or change the record of one step.</summary>
public abstract class StepActivity : AsyncCodeActivity
{
    private protected StepActivity() { }

    /// <summary>Server that stores the steps. Azure Blob is not supported.</summary>
    [Description(CoordinationActivity.ProviderDescription)]
    public CoordinationProvider Provider { get; set; }

    /// <summary>Connection string of the server. Read it from a Credential asset and never store it in the project.</summary>
    [RequiredArgument]
    [Description(CoordinationActivity.ConnectionStringDescription)]
    public InArgument<SecureString> ConnectionString { get; set; } = new();

    /// <summary>Business key and name of the step, as in <see cref="RunOnce"/>.</summary>
    [RequiredArgument]
    [Description(StepKey.KeyDescription)]
    public InArgument<string> Key { get; set; } = new();

    /// <summary>Which jobs share the key. Defaults to all jobs on this server.</summary>
    [Description(StepKey.ScopeDescription)]
    public KeyScope KeyScope { get; set; }

    /// <summary>Only for the scope Queue item. Text that stays the same when the item is retried.</summary>
    [Description(StepKey.QueueItemDescription)]
    public InArgument<string> QueueItem { get; set; } = new();

    /// <summary>The request, and an error to throw after the server has answered it.</summary>
    private protected abstract (RecordRequest Request, Exception? Failure) Prepare(AsyncCodeActivityContext context, string key);

    private protected abstract void Finish(AsyncCodeActivityContext context, LeaseTarget target, RecordState state, string? outputs);

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        if (StepKey.Problem(DisplayName, Provider, KeyScope, QueueItem) is { } problem) metadata.AddValidationError(problem);
        metadata.AddDefaultExtensionProvider(static () => new CoordinationServices());
    }

    /// <inheritdoc />
    protected sealed override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object state)
    {
        if (!Enum.IsDefined(Provider)) throw new ArgumentOutOfRangeException(nameof(Provider));
        var name = StepKey.Compose(context, DisplayName, KeyScope, Key.Get(context), QueueItem.Get(context));
        var connection = new NetworkCredential(string.Empty, ConnectionString.Get(context)).Password;
        if (string.IsNullOrWhiteSpace(connection)) throw new ArgumentException($"'{DisplayName}' needs a connection string.");
        var target = new LeaseTarget(Provider, StepKey.Primitive, ResourceKey.Create(StepKey.Primitive, name));
        var (request, failure) = Prepare(context, target.Key);
        var (services, provider) = (context.GetExtension<CoordinationServices>() ?? CoordinationServices.Shared, Provider);
        var run = new Run(target, failure);
        context.UserState = run;
        // Not every driver reacts to a cancellation in time.
        return AsyncStep.Begin(() => AskAsync(services, provider, connection, request, run.Cancel.Token)
            .WaitAsync(run.Cancel.Token), run.Cancel, callback, state);
    }

    private static async Task<RecordAnswer> AskAsync(CoordinationServices services, CoordinationProvider provider, string connection,
        RecordRequest request, CancellationToken cancellation)
    {
        await using var store = services.Open(provider, connection);
        await store.ConnectAsync(cancellation).ConfigureAwait(false);
        return await store.AskAsync(request, cancellation).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected sealed override void EndExecute(AsyncCodeActivityContext context, IAsyncResult result)
    {
        var (run, done) = ((Run)context.UserState, (Task<RecordAnswer>)result);
        if (done.IsCanceled)
        {
            context.MarkCanceled();
            return;
        }
        var (state, outputs) = done.GetAwaiter().GetResult();
        Finish(context, run.Target, state, outputs);
        if (run.Failure is not null) throw run.Failure;
    }

    /// <inheritdoc />
    protected sealed override void Cancel(AsyncCodeActivityContext context) => ((Run)context.UserState).Cancel.Cancel();

    private sealed record Run(LeaseTarget Target, Exception? Failure)
    {
        internal CancellationTokenSource Cancel { get; } = new();
    }
}
