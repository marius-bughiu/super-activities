using System.Activities.DesignViewModels;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for <see cref="MarkStepDone"/>.</summary>
public sealed class MarkStepDoneViewModel : StepViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public MarkStepDoneViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="MarkStepDone.Retention"/>
    public DesignInArgument<TimeSpan> Retention { get; set; } = new();
    /// <inheritdoc cref="MarkStepDone.Outputs"/>
    public DesignInArgument<Dictionary<string, object>> Outputs { get; set; } = new();
    /// <inheritdoc cref="MarkStepDone.AlreadyDone"/>
    public DesignOutArgument<bool> AlreadyDone { get; set; } = new();

    /// <summary>Configures what is kept about the step.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        CoordinationViewModel.Configure(Retention, 12, "Retention", StepKey.RetentionDescription);
        CoordinationViewModel.Configure(Outputs, 13, "Outputs", StepOutputs.Description);
        CoordinationViewModel.Configure(AlreadyDone, 14, "Already done", MarkStepDone.AlreadyDoneDescription);
    }
}
