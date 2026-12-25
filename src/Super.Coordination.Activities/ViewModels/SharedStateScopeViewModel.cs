using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for the body and the server of a scope that shares its state.</summary>
public abstract class SharedStateScopeViewModel : DesignPropertiesViewModel
{
    private protected SharedStateScopeViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="SharedStateScope.Body"/>
    public DesignProperty<ActivityAction> Body { get; set; } = new();
    /// <inheritdoc cref="SharedStateScope.SharedBy"/>
    public DesignProperty<StateSharing> SharedBy { get; set; } = new();
    /// <inheritdoc cref="SharedStateScope.Provider"/>
    public DesignProperty<CoordinationProvider> Provider { get; set; } = new();
    /// <inheritdoc cref="SharedStateScope.ConnectionString"/>
    public DesignInArgument<SecureString> ConnectionString { get; set; } = new();

    /// <summary>Configures the editor for the steps in the scope and the server.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        CoordinationViewModel.ConfigureState(DisplayName, SharedBy, Provider, ConnectionString);
        CoordinationViewModel.Configure(Body, 0, "Body", SharedStateScope.BodyDescription);
        Body.IsRequired = true;
        Body.IsPrincipal = true;
        Body.Widget = new DefaultWidget { Type = ViewModelWidgetType.Container };
    }
}
