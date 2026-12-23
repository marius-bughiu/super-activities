using System.Activities;
using System.ComponentModel;

namespace Super.Coordination.Activities;

/// <summary>Forgets a finished step, so that it can run again before its retention ends.</summary>
[DisplayName(Name)]
[Description("Forgets a finished step, so that it can run again.")]
public sealed class ClearIdempotencyKey : StepActivity
{
    internal const string WasClearedDescription = "True when a finished step was removed. False when there was none.";
    private const string Name = "Clear Idempotency Key";

    /// <summary>Creates a Clear Idempotency Key activity.</summary>
    public ClearIdempotencyKey() => DisplayName = Name;

    /// <summary>True when a finished step was removed. False when there was none.</summary>
    [Description(WasClearedDescription)]
    public OutArgument<bool> WasCleared { get; set; } = new();

    private protected override (RecordRequest, Exception?) Prepare(AsyncCodeActivityContext context, string key) =>
        (new(RecordOperation.Clear, key), null);

    private protected override void Finish(AsyncCodeActivityContext context, LeaseTarget target, RecordState state, string? outputs)
    {
        // Without its claim the running job could not record its result, and a second one could enter.
        if (state == RecordState.Claimed) throw StepInProgressException.Create(DisplayName, target);
        WasCleared.Set(context, state == RecordState.Changed);
    }
}
