using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Messaging.Activities.ViewModels;

/// <summary>Studio designer for <see cref="AcknowledgeMessage"/>.</summary>
public sealed class AcknowledgeMessageViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public AcknowledgeMessageViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="AcknowledgeMessage.Message"/>
    public DesignInArgument<BrokerMessage> Message { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        MessagingDesigner.Initialize(DisplayName);
        MessagingDesigner.Configure(Message, 1, "Message", AcknowledgeMessage.MessageDescription, principal: true, required: true);
    }
}
