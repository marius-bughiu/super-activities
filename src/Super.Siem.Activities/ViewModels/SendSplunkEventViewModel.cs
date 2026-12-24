using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Siem.Activities.ViewModels;

/// <summary>Studio designer for <see cref="SendSplunkEvent"/>.</summary>
public sealed class SendSplunkEventViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public SendSplunkEventViewModel(IDesignServices services) : base(services) { }

    /// <summary>Display-only setup instructions for security events.</summary>
    public DesignProperty<string> Note { get; set; } = new();

    /// <inheritdoc cref="SendSplunkEvent.EventName"/>
    public DesignInArgument<string> EventName { get; set; } = new();

    /// <inheritdoc cref="SendSplunkEvent.EventProperties"/>
    public DesignProperty<Dictionary<string, InArgument>> EventProperties { get; set; } = new();

    /// <inheritdoc cref="SendSplunkEvent.Index"/>
    public DesignInArgument<string> Index { get; set; } = new();

    /// <inheritdoc cref="SendSplunkEvent.SourceType"/>
    public DesignInArgument<string> SourceType { get; set; } = new();

    /// <inheritdoc cref="SendSplunkEvent.Accepted"/>
    public DesignOutArgument<bool> Accepted { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecurityDesigner.Initialize(DisplayName, Note, "This step also needs `SUPER_SIEM_SPLUNK_URL` and a token.");
        SecurityDesigner.Configure(EventName, 1, "Event Name", SendSecurityEvent.EventNameDescription, principal: true);
        EventName.IsRequired = true;
        SecurityDesigner.Configure(EventProperties, 2, "Event Properties", SendSecurityEvent.PropertiesDescription);
        SecurityDesigner.ShowRows(EventProperties);
        SecurityDesigner.Configure(Index, 3, "Index", SendSplunkEvent.IndexDescription);
        SecurityDesigner.Configure(SourceType, 4, "Source Type", SendSplunkEvent.SourceTypeDescription);
        SecurityDesigner.Configure(Accepted, 5, "Accepted", SendSplunkEvent.AcceptedDescription);
    }
}
