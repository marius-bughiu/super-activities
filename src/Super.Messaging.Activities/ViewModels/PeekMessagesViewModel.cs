using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Messaging.Activities.ViewModels;

/// <summary>Studio designer for <see cref="PeekMessages"/>.</summary>
public sealed class PeekMessagesViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public PeekMessagesViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="PeekMessages.Source"/>
    public DesignInArgument<string> Source { get; set; } = new();

    /// <inheritdoc cref="PeekMessages.MaxMessages"/>
    public DesignInArgument<int> MaxMessages { get; set; } = new();

    /// <inheritdoc cref="PeekMessages.Messages"/>
    public DesignOutArgument<BrokerMessage[]> Messages { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        MessagingDesigner.Initialize(DisplayName);
        MessagingDesigner.Configure(Source, 1, "Source", PeekMessages.SourceDescription, principal: true, required: true);
        MessagingDesigner.Configure(MaxMessages, 2, "Maximum messages", PeekMessages.MaxMessagesDescription, principal: true);
        MessagingDesigner.Configure(Messages, 3, "Messages", PeekMessages.MessagesDescription, principal: true);
    }
}
