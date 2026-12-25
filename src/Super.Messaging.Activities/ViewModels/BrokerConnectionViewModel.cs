using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Messaging.Activities.ViewModels;

/// <summary>Shared Studio designer for the connection scopes in the provider packages.</summary>
public abstract class BrokerConnectionViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    protected BrokerConnectionViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="BrokerConnection.Body"/>
    public DesignProperty<ActivityAction> Body { get; set; } = new();

    /// <inheritdoc cref="BrokerConnection.Timeout"/>
    public DesignInArgument<TimeSpan> Timeout { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        MessagingDesigner.Initialize(DisplayName);
        Configure(Body, 100, "Body", BrokerConnection.BodyDescription, principal: true, required: true);
        Body.Widget = new DefaultWidget { Type = ViewModelWidgetType.Container };
        Configure(Timeout, 90, "Timeout", BrokerConnection.TimeoutDescription);
    }

    /// <summary>Sets the label, help and position of a provider property. Use an order below 90.</summary>
    protected static void Configure(DesignProperty property, int order, string label, string description,
        bool principal = false, bool required = false) =>
        MessagingDesigner.Configure(property, order, label, description, principal, required);
}
