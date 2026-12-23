using System.Activities;
using System.ComponentModel;
using System.Diagnostics;

namespace Super.Coordination.Activities;

/// <summary>
/// Runs its body unless a job has already finished the step with this key. A body that fails or is canceled
/// can run again. A crash after the side effect and before the end of the body repeats the step.
/// </summary>
[DisplayName(Name)]
[Description("Skips its body when a job has already finished the step with this key.")]
public sealed class RunOnce : CoordinationScope
{
    internal const string OutputsDescription = "Optional dictionary that the body fills. A skipped step returns the stored values in it. " + StepOutputs.Description;
    internal const string SkippedDescription = "True when the step was already done and the body did not run.";
    private const string Name = "Run Once";

    /// <summary>Creates a Run Once activity.</summary>
    public RunOnce() => DisplayName = Name;

    /// <summary>Business key and name of the step, for example the invoice number plus "/post". It is case-sensitive.</summary>
    [RequiredArgument]
    [Description(StepKey.KeyDescription)]
    public InArgument<string> Key { get; set; } = new();

    /// <summary>Which jobs share the key. Defaults to all jobs on this server.</summary>
    [Description(StepKey.ScopeDescription)]
    public KeyScope KeyScope { get; set; }

    /// <summary>Only for the scope Queue item. Text that stays the same when the item is retried.</summary>
    [Description(StepKey.QueueItemDescription)]
    public InArgument<string> QueueItem { get; set; } = new();

    /// <summary>How long a finished step is remembered. Defaults to 30 days.</summary>
    [Description(StepKey.RetentionDescription)]
    public InArgument<TimeSpan> Retention { get; set; } = TimeSpan.FromDays(30);

    /// <summary>Optional dictionary that the body fills. A skipped step returns the stored values in it.</summary>
    [Description(OutputsDescription)]
    public InOutArgument<Dictionary<string, object>> Outputs { get; set; } = new();

    /// <summary>True when the step was already done and the body did not run.</summary>
    [Description(SkippedDescription)]
    public OutArgument<bool> Skipped { get; set; } = new();

    private bool KeepsOutputs => Outputs?.Expression is not null;

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        if (StepKey.Problem(DisplayName, Provider, KeyScope, QueueItem) is { } problem) metadata.AddValidationError(problem);
    }

    private protected override (string, string?, int) Identify(NativeActivityContext context)
    {
        Skipped.Set(context, false);
        StepKey.CheckRetention(Retention.Get(context));
        return (StepKey.Primitive, StepKey.Compose(context, DisplayName, KeyScope, Key.Get(context), QueueItem.Get(context)), 1);
    }

    private protected override ICoordinationStore Open(ICoordinationStore store) => new StepClaims(store);

    private protected override void OnBusy(NativeActivityContext context, LeaseRun run) =>
        run.Failure = StepInProgressException.Create(DisplayName, run.Target);

    private protected override void OnOver(NativeActivityContext context, LeaseRun run)
    {
        Skipped.Set(context, true);
        var stored = ((StepClaims)run.Session.Store!).Outputs;
        var note = KeepsOutputs && stored is null ? " It has no stored outputs." : "";
        CoordinationDiagnostics.Log(context, TraceEventType.Information,
            $"{DisplayName} skipped its body, because {run.Target} is already done.{note}");
        if (!KeepsOutputs) return;
        try { Outputs.Set(context, StepOutputs.Read(stored)); }
        catch (StepOutputException ex) { run.Failure = ex; }
    }

    private protected override void OnCompleted(NativeActivityContext context, LeaseRun run)
    {
        string? outputs = null;
        try { outputs = KeepsOutputs && Outputs.Get(context) is { } values ? StepOutputs.Write(values, SecretNames.Of(context)) : null; }
        // The side effect has happened. Record that first, because a repeated step would do more harm.
        catch (StepOutputException ex) { run.Failure = ex; }
        var (claims, retention) = ((StepClaims)run.Session.Store!, Retention.Get(context));
        run.Result = () => claims.CompleteAsync(retention, outputs);
    }

    private protected override void Report(NativeActivityContext context, LeaseRun run)
    {
        if (run.Result is null || run.End is not { Held: true, Problem: { } problem })
        {
            base.Report(context, run);
            return;
        }
        // A failure because of the outputs would make another job repeat the step. This time nothing would stop that job.
        if (run.Failure is StepOutputException refused) (problem, run.Failure) = ($"{problem} {refused.Message}", null);
        CoordinationDiagnostics.Log(context, TraceEventType.Error,
            $"{DisplayName} finished {run.Target} but could not record that. {problem} The step can run again if this job is repeated.");
    }
}
