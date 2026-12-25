using System.Activities;
using System.ComponentModel;
using System.Security;
using Super.Shared;

namespace Super.Coordination.Activities;

/// <summary>Server and name shared by the activities that read or change a circuit without running a body.</summary>
public abstract class CircuitActivity : AsyncCodeActivity
{
    private protected CircuitActivity() { }

    /// <summary>Whether all jobs share the circuit or only the steps of this job. Defaults to all jobs.</summary>
    [Description(SharedState.SharedByDescription)]
    public StateSharing SharedBy { get; set; }

    /// <summary>Server that keeps the circuit for all jobs. Azure Blob is not supported.</summary>
    [Description(SharedState.ProviderDescription)]
    public CoordinationProvider Provider { get; set; }

    /// <summary>
    /// Connection string of the server. Read it from a Credential asset and never store it in the project.
    /// Leave it empty when only this job shares the circuit.
    /// </summary>
    [Description(SharedState.ConnectionStringDescription)]
    public InArgument<SecureString> ConnectionString { get; set; } = new();

    /// <summary>Name of the dependency, as in <see cref="CircuitBreakerScope"/>.</summary>
    [RequiredArgument]
    [Description(SharedState.CircuitDescription)]
    public InArgument<string> Resource { get; set; } = new();

    /// <summary>Returns the new state, or null to change nothing.</summary>
    private protected abstract Circuit? Change(Circuit circuit);

    private protected abstract void Finish(AsyncCodeActivityContext context, LeaseTarget target, Circuit before, long now);

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        metadata.AddDefaultExtensionProvider(static () => new CoordinationServices());
        if (SharedState.Problem(DisplayName, SharedBy, Provider, ConnectionString) is { } problem) metadata.AddValidationError(problem);
    }

    /// <inheritdoc />
    protected sealed override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object state)
    {
        var shared = SharedState.Create(context, DisplayName, CircuitBreakerScope.Primitive, Resource.Get(context), SharedBy, Provider,
            ConnectionString.Get(context));
        var cancel = new CancellationTokenSource();
        context.UserState = (shared.Target, cancel);
        // Not every driver reacts to a cancellation in time.
        return AsyncStep.Begin(() => new SharedCircuit(shared).ChangeAsync((circuit, _) => Change(circuit), cancel.Token)
            .WaitAsync(cancel.Token), cancel, callback, state);
    }

    /// <inheritdoc />
    protected sealed override void EndExecute(AsyncCodeActivityContext context, IAsyncResult result)
    {
        var done = (Task<(Circuit Before, Circuit? After, long Now, TimeSpan Asked)>)result;
        if (done.IsCanceled)
        {
            context.MarkCanceled();
            return;
        }
        var (before, _, now, _) = done.GetAwaiter().GetResult();
        Finish(context, State(context).Target, before, now);
    }

    /// <inheritdoc />
    protected sealed override void Cancel(AsyncCodeActivityContext context) => State(context).Cancel.Cancel();

    private static (LeaseTarget Target, CancellationTokenSource Cancel) State(AsyncCodeActivityContext context) =>
        ((LeaseTarget, CancellationTokenSource))context.UserState;
}
