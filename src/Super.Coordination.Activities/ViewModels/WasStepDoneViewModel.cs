using System.Activities.DesignViewModels;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for <see cref="WasStepDone"/>.</summary>
public sealed class WasStepDoneViewModel : StepViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public WasStepDoneViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="WasStepDone.IsDone"/>
    public DesignOutArgument<bool> IsDone { get; set; } = new();
    /// <inheritdoc cref="WasStepDone.Outputs"/>
    public DesignOutArgument<Dictionary<string, object>> Outputs { get; set; } = new();

    /// <summary>Configures the result and the stored values.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        CoordinationViewModel.Configure(IsDone, 12, "Is done", WasStepDone.IsDoneDescription);
        CoordinationViewModel.Configure(Outputs, 13, "Outputs", WasStepDone.OutputsDescription);
    }
}
