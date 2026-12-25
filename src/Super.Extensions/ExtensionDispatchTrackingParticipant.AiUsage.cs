using System.Activities;
using System.Activities.Tracking;

namespace Super.Extensions;

internal sealed partial class ExtensionDispatchTrackingParticipant
{
    private IAiUsageSource? _usage;
    private ActivityStateRecord? _dispatching;

    /// <summary>What the counter has seen. It lives here for the same reasons as <see cref="SummaryState"/>.</summary>
    internal object? AiUsageState;

    /// <summary>Totals of the earlier parts of a workflow that was suspended.</summary>
    internal string? EarlierAiUsage { get; set; }

    /// <summary>
    /// The budget gate. An activity asks before each AI call and lets the exception fault it. Does nothing unless the
    /// Governance package counts this run.
    /// </summary>
    /// <param name="step">Instance of the activity, so that a refused call is not counted when the activity ends.</param>
    /// <exception cref="AiBudgetExceededException">A budget is used up.</exception>
    internal void EnsureAiBudget(string? step) => WithUsage<object?>(source => { source.EnsureBudget(this, step); return null; });

    /// <summary>The counts of this part of the run, or null if nothing counts them.</summary>
    internal AiUsage? ReadAiUsage() => WithUsage(source => source.Read(this));

    internal string? SaveAiUsage() => WithUsage(source => source.Save(this)) ?? EarlierAiUsage;

    private void CountAiCall(ActivityInfo step, AiCall call) =>
        WithUsage<object?>(source => { source.Report(this, step, call); return null; });

    private void FinishAiUsage() => WithUsage<object?>(source => { source.Finish(this); return null; });

    // A defect in the counter must not break the job. Only the exception for a used up budget may leave.
    private T? WithUsage<T>(Func<IAiUsageSource, T?> call)
    {
        if (!Ready || Configuration?.Disabled == true || _usage is not { } source || Skip(source)) return default;
        using var scope = new RuntimeScope(_runtime, _settings, dispatcher: this);
        try
        {
            var result = call(source);
            Failures.RecordSuccess(source, nameof(IAiUsageSource));
            return result;
        }
        catch (Exception ex) when (ex is not AiBudgetExceededException)
        {
            Failures.RecordFailure(source, nameof(IAiUsageSource), null, ex, includeMessage: false);
            return default;
        }
    }

    /// <summary>
    /// A text input of the activity whose record is being delivered. It ignores the capture settings, so a caller may
    /// compare the text with a list and must never keep or send it.
    /// </summary>
    internal string? PeekInput(ExtensionExecutionContext context, string name) => PeekArgument(context, name) as string;

    /// <summary>An argument of that activity. The rules of <see cref="PeekInput"/> apply to everything in it.</summary>
    internal object? PeekArgument(ExtensionExecutionContext context, string name)
    {
        if (IsCode || _dispatching is not { } record || record.Activity.InstanceId != context.InstanceId) return null;
        // See ReadArguments. The new record reads the arguments of the live instance.
        var live = new ActivityStateRecord(record.InstanceId, record.RecordNumber, record.Activity, record.State);
        return live.Arguments.TryGetValue(name, out var value) ? value : null;
    }

    /// <summary>The activity of a step, or null if this run does not follow it.</summary>
    internal Activity? DefinitionOf(string id) => EnsureMap().TryGetValue(id, out var step) ? step.Activity : null;

    /// <summary>
    /// The innermost parallel branch around a step, or null outside of one. Its other branches run at the same time.
    /// Only the name tells that a container runs its children in parallel.
    /// </summary>
    /// <param name="id">ID of the definition.</param>
    /// <param name="repeats">Several iterations of the branch run at the same time.</param>
    internal string? BranchOf(string id, out bool repeats)
    {
        repeats = false;
        var map = EnsureMap();
        while (map.TryGetValue(id, out var step) && step.ParentId is { } parent && map.TryGetValue(parent, out var container))
        {
            string type = container.Activity.GetType().Name;
            repeats = type.StartsWith("ParallelForEach", StringComparison.Ordinal);
            if (type.StartsWith("Parallel", StringComparison.Ordinal)) return id;
            id = parent;
        }
        return null;
    }

    /// <summary>
    /// Offer a security event of the whole run. Unlike an AI record it may find no destination without a warning.
    /// </summary>
    /// <param name="publish">False if the other sinks get the same content in a record of their own.</param>
    internal void OfferRunEvent(RunContext run, SecurityRecord record, bool publish = true) =>
        Offer(run, record, required: false, publish);
}
