using System.Activities.DesignViewModels;
using System.Security;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for the circuit and the server that keeps it.</summary>
public abstract class CircuitViewModel : DesignPropertiesViewModel
{
    private protected CircuitViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CircuitActivity.Resource"/>
    public DesignInArgument<string> Resource { get; set; } = new();
    /// <inheritdoc cref="CircuitActivity.SharedBy"/>
    public DesignProperty<StateSharing> SharedBy { get; set; } = new();
    /// <inheritdoc cref="CircuitActivity.Provider"/>
    public DesignProperty<CoordinationProvider> Provider { get; set; } = new();
    /// <inheritdoc cref="CircuitActivity.ConnectionString"/>
    public DesignInArgument<SecureString> ConnectionString { get; set; } = new();

    /// <summary>Configures the settings that select one circuit.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        CoordinationViewModel.ConfigureState(DisplayName, SharedBy, Provider, ConnectionString);
        CoordinationViewModel.ConfigureResource(Resource, SharedState.CircuitDescription);
    }
}
