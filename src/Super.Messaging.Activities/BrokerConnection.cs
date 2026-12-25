using System.Activities;
using System.ComponentModel;
using Super.Shared;

namespace Super.Messaging.Activities;

/// <summary>
/// Base of the connection scopes in the provider packages. It opens one session, runs
/// <see cref="Body"/> and closes the session however the body ends. Received messages can only be
/// settled inside the scope. The job cannot be suspended while it is open.
/// </summary>
public abstract class BrokerConnection : NativeActivity
{
    internal const string BodyDescription = "Activities that publish, receive or settle messages through this connection. They cannot suspend the job.";
    internal const string TimeoutDescription = "Time limit for connecting and for each broker operation. Receive Messages adds its own maximum wait.";

    private static readonly SuspendGuard<BrokerConnection> Suspension = new("a connection is open");

    private readonly Variable<LiveConnection> _live = new();
    private readonly Variable<NoPersistHandle> _noPersist = new();
    private readonly Step _open = new((live, token) => live.OpenAsync(token));
    // Closing continues when the workflow is canceled. It has its own time limit.
    private readonly Step _close = new(async (live, _) =>
    {
        await live.CloseAsync().ConfigureAwait(false);
        return LiveConnection.None;
    });
    // A definition does not change after its first run, so one check is enough. Empty means no problem.
    private string? _problem;

    /// <summary>Sets the display name of the provider's scope.</summary>
    protected BrokerConnection(string title)
    {
        DisplayName = BrokerActivity.PrivateName(title);
        Constraints.Add(Suspension.CreateConstraint());
    }

    /// <summary>The activities that use this connection. They cannot suspend the job.</summary>
    [Description(BodyDescription)]
    public ActivityAction? Body { get; set; }

    /// <summary>Time limit for connecting and for each broker operation. Defaults to 30 seconds.</summary>
    [Description(TimeoutDescription)]
    public InArgument<TimeSpan> Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Always true. Super's argument capture skips this scope and everything inside it, including
    /// fault messages, so payloads and credentials stay out of telemetry.
    /// </summary>
    [Browsable(false)]
    public bool Private => true;

    /// <summary>
    /// Reads and checks the provider's arguments on the workflow thread. The returned function then
    /// connects outside of it. Throw an argument error here before any network call.
    /// </summary>
    protected abstract Func<CancellationToken, Task<BrokerSession>> PrepareSession(NativeActivityContext context,
        TimeSpan timeout);

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        if (Body?.Handler == null) metadata.AddValidationError("Add at least one activity to Body.");
        metadata.AddImplementationVariable(_live);
        metadata.AddImplementationVariable(_noPersist);
        metadata.AddImplementationChild(_open);
        metadata.AddImplementationChild(_close);
    }

    /// <inheritdoc />
    protected sealed override void Execute(NativeActivityContext context)
    {
        // Not every host evaluates the constraint.
        _problem ??= Suspension.Inspect(this) ?? "";
        if (_problem.Length > 0) throw new InvalidOperationException(_problem);
        var timeout = BrokerActivity.Duration(Timeout.Get(context), nameof(Timeout));
        var live = new LiveConnection(PrepareSession(context, timeout), timeout);

        // A socket and its unsettled messages cannot move to another executor process.
        _noPersist.Get(context).Enter(context);
        _live.Set(context, live);
        live.AddTo(context);
        context.ScheduleActivity(_open, OnOpened);
    }

    private void OnOpened(NativeActivityContext context, ActivityInstance step)
    {
        if (context.IsCancellationRequested || step.State != ActivityInstanceState.Closed) Close(context, step);
        else context.ScheduleAction(Body, Close);
    }

    private void Close(NativeActivityContext context, ActivityInstance child) => context.ScheduleActivity(_close, OnClosed);

    private void OnClosed(NativeActivityContext context, ActivityInstance step)
    {
        _noPersist.Get(context).Exit(context);
        if (context.IsCancellationRequested) context.MarkCanceled();
    }

    // The default cancellation skips the completion callbacks, which would leave the connection open.
    /// <inheritdoc />
    protected sealed override void Cancel(NativeActivityContext context) => context.CancelChildren();

    /// <inheritdoc />
    protected sealed override void Abort(NativeActivityAbortContext context)
    {
        // An abort or an unhandled error runs no completion callback, and the executor may exit next.
        // Wait for the close, which is limited to a few seconds, so that the broker hears about it.
        if (_live.Get(context) is { } live) Task.Run(live.CloseAsync).Wait();
        base.Abort(context);
    }

    private sealed class Step(Func<LiveConnection, CancellationToken, Task<BrokerMessage[]>> run)
        : BrokerActivity("Broker Connection")
    {
        private protected override Func<CancellationToken, Task<BrokerMessage[]>> Prepare(AsyncCodeActivityContext context,
            LiveConnection live) => token => run(live, token);
    }
}
