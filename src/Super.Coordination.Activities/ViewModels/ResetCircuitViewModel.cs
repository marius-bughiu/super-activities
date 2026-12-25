using System.Activities.DesignViewModels;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ResetCircuit"/>.</summary>
public sealed class ResetCircuitViewModel : CircuitViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ResetCircuitViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ResetCircuit.WasOpen"/>
    public DesignOutArgument<bool> WasOpen { get; set; } = new();

    /// <summary>Configures the result.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        CoordinationViewModel.Configure(WasOpen, 12, "Was open", ResetCircuit.WasOpenDescription);
    }
}
