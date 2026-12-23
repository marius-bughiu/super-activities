using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for the body of a coordination scope.</summary>
public abstract class CoordinationScopeViewModel : CoordinationViewModel
{
    private protected CoordinationScopeViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CoordinationScope.Body"/>
    public DesignProperty<ActivityAction> Body { get; set; } = new();

    /// <summary>Configures the editor for the steps in the scope.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Configure(Body, 0, "Body", CoordinationScope.BodyDescription);
        Body.IsRequired = true;
        Body.IsPrincipal = true;
        Body.Widget = new DefaultWidget { Type = ViewModelWidgetType.Container };
    }
}
