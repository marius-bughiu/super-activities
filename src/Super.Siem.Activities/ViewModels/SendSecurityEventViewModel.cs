using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Siem.Activities.ViewModels;

/// <summary>Studio designer for <see cref="SendSecurityEvent"/>.</summary>
public sealed class SendSecurityEventViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public SendSecurityEventViewModel(IDesignServices services) : base(services) { }

    /// <summary>Display-only setup instructions for security events.</summary>
    public DesignProperty<string> Note { get; set; } = new();

    /// <inheritdoc cref="SendSecurityEvent.EventName"/>
    public DesignInArgument<string> EventName { get; set; } = new();

    /// <inheritdoc cref="SendSecurityEvent.EventProperties"/>
    public DesignProperty<Dictionary<string, InArgument>> EventProperties { get; set; } = new();

    /// <inheritdoc cref="SendSecurityEvent.Accepted"/>
    public DesignOutArgument<bool> Accepted { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecurityDesigner.Initialize(DisplayName, Note);
        SecurityDesigner.Configure(EventName, 1, "Event Name", SendSecurityEvent.EventNameDescription, principal: true);
        EventName.IsRequired = true;
        SecurityDesigner.Configure(EventProperties, 2, "Event Properties", SendSecurityEvent.PropertiesDescription);
        SecurityDesigner.ShowRows(EventProperties);
        SecurityDesigner.Configure(Accepted, 3, "Accepted", SendSecurityEvent.AcceptedDescription);
    }
}
