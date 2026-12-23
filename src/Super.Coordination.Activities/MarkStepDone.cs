using System.Activities;
using System.ComponentModel;

namespace Super.Coordination.Activities;

/// <summary>Records that a step is finished, for a workflow that cannot hold the step in Run Once.</summary>
[DisplayName(Name)]
[Description("Records that a step is finished, so that Run Once and Was Step Done know it.")]
public sealed class MarkStepDone : StepActivity
{
    internal const string AlreadyDoneDescription = "True when the step was recorded before. The earlier record and its outputs stay.";
    private const string Name = "Mark Step Done";

    /// <summary>Creates a Mark Step Done activity.</summary>
    public MarkStepDone() => DisplayName = Name;

    /// <summary>How long the step is remembered. Defaults to 30 days.</summary>
    [Description(StepKey.RetentionDescription)]
    public InArgument<TimeSpan> Retention { get; set; } = TimeSpan.FromDays(30);

    /// <summary>Optional plain values to store with the step.</summary>
    [Description(StepOutputs.Description)]
    public InArgument<Dictionary<string, object>> Outputs { get; set; } = new();

    /// <summary>True when the step was recorded before. The earlier record and its outputs stay.</summary>
    [Description(AlreadyDoneDescription)]
    public OutArgument<bool> AlreadyDone { get; set; } = new();

    private protected override (RecordRequest, Exception?) Prepare(AsyncCodeActivityContext context, string key)
    {
        var retention = StepKey.CheckRetention(Retention.Get(context));
        string? outputs = null;
        Exception? failure = null;
        try { outputs = Outputs.Get(context) is { } values ? StepOutputs.Write(values, SecretNames.Of(context)) : null; }
        // The step itself is done. Record that first, as Run Once does.
        catch (StepOutputException ex) { failure = ex; }
        return (new(RecordOperation.Mark, key, Guid.NewGuid().ToString("N"), retention, outputs), failure);
    }

    private protected override void Finish(AsyncCodeActivityContext context, LeaseTarget target, RecordState state, string? outputs)
    {
        if (state is not (RecordState.Changed or RecordState.Done)) throw StepInProgressException.Create(DisplayName, target);
        AlreadyDone.Set(context, state == RecordState.Done);
    }
}
