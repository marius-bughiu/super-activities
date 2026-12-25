using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Messaging.Activities.ViewModels;

/// <summary>Studio designer for <see cref="AbandonMessage"/>.</summary>
public sealed class AbandonMessageViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public AbandonMessageViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="AbandonMessage.Message"/>
    public DesignInArgument<BrokerMessage> Message { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        MessagingDesigner.Initialize(DisplayName);
        MessagingDesigner.Configure(Message, 1, "Message", AbandonMessage.MessageDescription, principal: true, required: true);
    }
}
