using System.Activities.DesignViewModels;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for <see cref="GetCircuitState"/>.</summary>
public sealed class GetCircuitStateViewModel : CircuitViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public GetCircuitStateViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="GetCircuitState.State"/>
    public DesignOutArgument<CircuitState> State { get; set; } = new();
    /// <inheritdoc cref="GetCircuitState.RetryAfter"/>
    public DesignOutArgument<TimeSpan> RetryAfter { get; set; } = new();

    /// <summary>Configures the results.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        CoordinationViewModel.Configure(State, 12, "State", GetCircuitState.StateDescription);
        CoordinationViewModel.Configure(RetryAfter, 13, "Retry after", GetCircuitState.RetryAfterDescription);
    }
}
