using System.Activities.DesignViewModels;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for <see cref="SemaphoreScope"/>.</summary>
public sealed class SemaphoreScopeViewModel : CoordinationScopeViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public SemaphoreScopeViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="SemaphoreScope.Resource"/>
    public DesignInArgument<string> Resource { get; set; } = new();
    /// <inheritdoc cref="SemaphoreScope.MaxHolders"/>
    public DesignInArgument<int> MaxHolders { get; set; } = new();

    /// <summary>Configures the resource and limit editors.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        ConfigureResource(Resource);
        Configure(MaxHolders, 2, "Maximum holders", SemaphoreScope.MaxHoldersDescription);
        MaxHolders.IsPrincipal = true;
    }
}
