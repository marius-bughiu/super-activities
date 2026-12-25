using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Messaging.Activities.ViewModels;

/// <summary>Studio designer for <see cref="DeadLetterMessage"/>.</summary>
public sealed class DeadLetterMessageViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public DeadLetterMessageViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="DeadLetterMessage.Message"/>
    public DesignInArgument<BrokerMessage> Message { get; set; } = new();

    /// <inheritdoc cref="DeadLetterMessage.Reason"/>
    public DesignInArgument<string> Reason { get; set; } = new();

    /// <inheritdoc cref="DeadLetterMessage.Description"/>
    public DesignInArgument<string> Description { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        MessagingDesigner.Initialize(DisplayName);
        MessagingDesigner.Configure(Message, 1, "Message", DeadLetterMessage.MessageDescription, principal: true, required: true);
        MessagingDesigner.Configure(Reason, 2, "Reason", DeadLetterMessage.ReasonDescription, principal: true, required: true);
        MessagingDesigner.Configure(Description, 3, "Description", DeadLetterMessage.DescriptionDescription);
    }
}
