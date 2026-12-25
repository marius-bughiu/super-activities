using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Messaging.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ReceiveMessages"/>.</summary>
public sealed class ReceiveMessagesViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ReceiveMessagesViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ReceiveMessages.Source"/>
    public DesignInArgument<string> Source { get; set; } = new();

    /// <inheritdoc cref="ReceiveMessages.MaxMessages"/>
    public DesignInArgument<int> MaxMessages { get; set; } = new();

    /// <inheritdoc cref="ReceiveMessages.MaxWait"/>
    public DesignInArgument<TimeSpan> MaxWait { get; set; } = new();

    /// <inheritdoc cref="ReceiveMessages.Messages"/>
    public DesignOutArgument<BrokerMessage[]> Messages { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        MessagingDesigner.Initialize(DisplayName);
        MessagingDesigner.Configure(Source, 1, "Source", ReceiveMessages.SourceDescription, principal: true, required: true);
        MessagingDesigner.Configure(MaxMessages, 2, "Maximum messages", ReceiveMessages.MaxMessagesDescription, principal: true);
        MessagingDesigner.Configure(MaxWait, 3, "Maximum wait", ReceiveMessages.MaxWaitDescription, principal: true);
        MessagingDesigner.Configure(Messages, 4, "Messages", ReceiveMessages.MessagesDescription, principal: true);
    }
}
