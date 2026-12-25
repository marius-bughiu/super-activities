using System.Activities;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Security;
using Super.Shared;

namespace Super.Coordination.Activities;

/// <summary>Server, wait and lease settings shared by the activities that take a lock.</summary>
public abstract class CoordinationActivity : NativeActivity
{
    internal const string ProviderDescription = "Server that decides who enters. Jobs exclude each other only on the same server and database.";
    internal const string ConnectionStringDescription = "Connection string of the server, or the SAS URL of an Azure Storage container. Read it from a Credential asset and never store it in the project.";
    internal const string WaitTimeoutDescription = "Longest wait for other jobs. Zero makes one attempt. Waiting jobs enter in no fixed order.";
    internal const string LeaseDurationDescription = "How long the server keeps the resource after this job stops responding. From 5 seconds to 1 hour, with Azure Blob 15 to 60 seconds. SQL Server frees a lock with the connection.";
    internal const string ResourceDescription = "Name that all competing jobs share. It is case-sensitive, and only its hash reaches the server and the log.";

    private readonly Variable<LeaseRun?> _run = new();
    private readonly Variable<NoPersistHandle> _noPersist = new();
    private readonly ActivityAction<Func<CancellationToken, Task>> _step = AsyncStep.Create();

    private protected CoordinationActivity() { }

    /// <summary>Server that decides who enters. Jobs exclude each other only on the same server and database.</summary>
    [Description(ProviderDescription)]
    public CoordinationProvider Provider { get; set; }

    /// <summary>
    /// Connection string of the server, or the SAS URL of an Azure Storage container. Read it from a
    /// Credential asset and never store it in the project.
    /// </summary>
    [RequiredArgument]
    [Description(ConnectionStringDescription)]
    public InArgument<SecureString> ConnectionString { get; set; } = new();

    /// <summary>Longest wait for other jobs. Defaults to five minutes. Zero makes one attempt.</summary>
    [Description(WaitTimeoutDescription)]
    public InArgument<TimeSpan> WaitTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How long the server keeps the resource after this job stops responding. Defaults to thirty seconds.
    /// SQL Server ignores it for a lock, which it frees with the connection.
    /// </summary>
    [Description(LeaseDurationDescription)]
    public InArgument<TimeSpan> LeaseDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Checks the inputs of the derived activity and names what it takes.</summary>
    private protected abstract (string Primitive, string? Name, int Permits) Describe(NativeActivityContext context);

    private protected virtual TimeSpan GetWait(NativeActivityContext context) => WaitTimeout.Get(context);

    private protected virtual ICoordinationStore Open(ICoordinationStore store) => store;

    private protected abstract void OnAcquired(NativeActivityContext context, LeaseRun run);

    /// <summary>Called instead of <see cref="OnAcquired"/> when the work is already done.</summary>
    private protected virtual void OnOver(NativeActivityContext context, LeaseRun run) { }

    private protected virtual void OnBusy(NativeActivityContext context, LeaseRun run) =>
        run.Failure = new LockNotAcquiredException(
            $"'{DisplayName}' did not get {run.Target} within {Seconds(run.Elapsed)} s, because other jobs kept it.");

    /// <summary>Reports how the lease ended, before the activity throws.</summary>
    private protected virtual void Report(NativeActivityContext context, LeaseRun run) =>
        CoordinationDiagnostics.Shared.Ended(context, DisplayName, run.Target, run.End);

    private protected LeaseRun GetRun(NativeActivityContext context) => _run.Get(context)!;

    private protected ActivityInstance Schedule(NativeActivityContext context, Func<CancellationToken, Task> work,
        CompletionCallback done) => context.ScheduleAction(_step, work, done);

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        metadata.AddImplementationVariable(_run);
        metadata.AddImplementationVariable(_noPersist);
        metadata.AddImplementationDelegate(_step);
        metadata.AddDefaultExtensionProvider(static () => new CoordinationServices());
    }

    /// <inheritdoc />
    protected sealed override void Execute(NativeActivityContext context)
    {
        var (primitive, name, permits) = Describe(context);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException($"'{DisplayName}' needs a resource name.");
        if (!Enum.IsDefined(Provider)) throw new ArgumentOutOfRangeException(nameof(Provider));
        if (WaitTimeout.Get(context) < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(WaitTimeout));
        var duration = LeaseDuration.Get(context);
        var (least, most) = Provider == CoordinationProvider.AzureBlob ? (15, 60) : (5, 3600);
        // A lock in SQL Server does not use the value.
        if ((Provider != CoordinationProvider.SqlServer || primitive == StepKey.Primitive) && (duration.TotalSeconds < least || duration.TotalSeconds > most))
            throw new ArgumentOutOfRangeException(nameof(LeaseDuration), $"Use {least} to {most} seconds with this provider.");
        var connection = new NetworkCredential(string.Empty, ConnectionString.Get(context)).Password;
        if (string.IsNullOrWhiteSpace(connection)) throw new ArgumentException($"'{DisplayName}' needs a connection string.");

        var target = new LeaseTarget(Provider, primitive, ResourceKey.Create(primitive, name));
        if (target.Equals(context.Properties.Find(target.Key)))
            throw new InvalidOperationException($"'{DisplayName}' would wait for its own job. A scope around it already holds {target}.");

        var services = context.GetExtension<CoordinationServices>() ?? CoordinationServices.Shared;
        var session = new LeaseSession(() => Open(services.Open(target.Provider, connection)),
            new LeaseRequest(target.Key, permits, duration), services.Clock);
        var run = new LeaseRun(target, session, services.Clock);
        // A live connection cannot move to another process. Enter before the first request, so that no
        // job is suspended while it holds a permit.
        _noPersist.Get(context).Enter(context);
        _run.Set(context, run);
        Ask(context, run, TimeSpan.Zero);
    }

    private void Ask(NativeActivityContext context, LeaseRun run, TimeSpan wait) =>
        Schedule(context, cancellation => run.AskAsync(wait, cancellation), OnAsked);

    private void OnAsked(NativeActivityContext context, ActivityInstance step)
    {
        var run = GetRun(context);
        var outcome = context.IsCancellationRequested ? "canceled"
            : run.Failure is not null ? "failed"
            : run.Acquired ? "acquired"
            : run.Session.IsOver ? "done" : "busy";
        var wait = GetWait(context);
        if (outcome == "busy" && !run.Waiting && wait > TimeSpan.Zero)
        {
            run.Waiting = true;
            CoordinationDiagnostics.Log(context, TraceEventType.Information,
                $"{DisplayName} waits up to {Seconds(wait)} s for {run.Target}.");
            Ask(context, run, wait);
            return;
        }

        CoordinationDiagnostics.Shared.Waited(run.Target, outcome, run.Session.Refused, run.Session.Attempts, run.Elapsed);
        if (outcome == "acquired")
        {
            if (run.Waiting)
                CoordinationDiagnostics.Log(context, TraceEventType.Information,
                    $"{DisplayName} got {run.Target} after {Seconds(run.Elapsed)} s.");
            if (!run.Session.IsLost)
            {
                OnAcquired(context, run);
                return;
            }
            // A busy workflow or a slow listener can delay this callback for longer than the lease.
            run.Failure = new LeaseLostException($"'{DisplayName}' lost {run.Target} before the next step could start. " +
                "No step ran without protection.");
        }
        if (outcome == "busy") OnBusy(context, run);
        if (outcome == "done") OnOver(context, run);
        Close(context, run);
    }

    private protected void Close(NativeActivityContext context, LeaseRun run)
    {
        run.Closing = true;
        if (context.IsCancellationRequested) run.Session.Hurry();
        Schedule(context, _ => run.EndAsync(), OnClosed);
    }

    private void OnClosed(NativeActivityContext context, ActivityInstance step)
    {
        var run = GetRun(context);
        if (run.Acquired)
        {
            Report(context, run);
            // The body's own exception stays. One about its outputs would claim that the step is recorded.
            if (!run.End.Held && run.Failure is null or StepOutputException)
                run.Failure = new LeaseLostException($"'{DisplayName}' lost {run.Target} before its body ended. " +
                    "Another job may have entered. Check the finished steps before repeating them.");
        }
        // An exception from a canceled activity would abort the whole workflow.
        if (context.IsCancellationRequested) context.MarkCanceled();
        else if (run.Failure is not null) ExceptionDispatchInfo.Throw(run.Failure);
    }

    /// <inheritdoc />
    protected override void Cancel(NativeActivityContext context)
    {
        // The default would refuse to schedule the release. A release that is already scheduled must still run.
        var run = GetRun(context);
        if (run.Closing) run.Session.Hurry();
        else context.CancelChildren();
    }

    /// <inheritdoc />
    protected override void Abort(NativeActivityAbortContext context)
    {
        // The workflow is over and cannot run another step. Release in the background.
        _run.Get(context)?.Session.CloseAsync().Forget();
        base.Abort(context);
    }

    private static string Seconds(TimeSpan time) => time.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture);
}
