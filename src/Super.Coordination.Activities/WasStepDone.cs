using System.Activities;
using System.ComponentModel;

namespace Super.Coordination.Activities;

/// <summary>
/// Tells whether a step with this key is finished. It does not claim the step, so two jobs can both get
/// False. Prefer Run Once when one body can hold the step.
/// </summary>
[DisplayName(Name)]
[Description("Tells whether a step is finished. Prefer Run Once when one body can hold the step.")]
public sealed class WasStepDone : StepActivity
{
    internal const string IsDoneDescription = "True when Run Once or Mark Step Done has finished the step. False also while a job still works on it.";
    internal const string OutputsDescription = "Values that were stored with the step. Empty when there are none.";
    private const string Name = "Was Step Done";

    /// <summary>Creates a Was Step Done activity.</summary>
    public WasStepDone() => DisplayName = Name;

    /// <summary>True when the step is finished. False also while a job still works on it.</summary>
    [Description(IsDoneDescription)]
    public OutArgument<bool> IsDone { get; set; } = new();

    /// <summary>Values that were stored with the step. Empty when there are none.</summary>
    [Description(OutputsDescription)]
    public OutArgument<Dictionary<string, object>> Outputs { get; set; } = new();

    private protected override (RecordRequest, Exception?) Prepare(AsyncCodeActivityContext context, string key) =>
        (new(RecordOperation.Find, key), null);

    private protected override void Finish(AsyncCodeActivityContext context, LeaseTarget target, RecordState state, string? outputs)
    {
        IsDone.Set(context, state == RecordState.Done);
        if (Outputs?.Expression is not null) Outputs.Set(context, StepOutputs.Read(outputs));
    }
}
