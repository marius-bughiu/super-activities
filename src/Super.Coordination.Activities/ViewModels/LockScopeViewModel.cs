using System.Activities.DesignViewModels;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for <see cref="LockScope"/>.</summary>
public sealed class LockScopeViewModel : CoordinationScopeViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public LockScopeViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="LockScope.Resource"/>
    public DesignInArgument<string> Resource { get; set; } = new();

    /// <summary>Configures the resource editor.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        ConfigureResource(Resource);
    }
}
