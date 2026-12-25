using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Messaging.Activities.ViewModels;

/// <summary>Studio designer for <see cref="PublishMessage"/>.</summary>
public sealed class PublishMessageViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public PublishMessageViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="PublishMessage.Destination"/>
    public DesignInArgument<string> Destination { get; set; } = new();

    /// <inheritdoc cref="PublishMessage.Body"/>
    public DesignInArgument<object> Body { get; set; } = new();

    /// <inheritdoc cref="PublishMessage.Key"/>
    public DesignInArgument<string> Key { get; set; } = new();

    /// <inheritdoc cref="PublishMessage.MessageId"/>
    public DesignInArgument<string> MessageId { get; set; } = new();

    /// <inheritdoc cref="PublishMessage.CorrelationId"/>
    public DesignInArgument<string> CorrelationId { get; set; } = new();

    /// <inheritdoc cref="PublishMessage.ContentType"/>
    public DesignInArgument<string> ContentType { get; set; } = new();

    /// <inheritdoc cref="PublishMessage.Headers"/>
    public DesignInArgument<Dictionary<string, string>> Headers { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        MessagingDesigner.Initialize(DisplayName);
        MessagingDesigner.Configure(Destination, 1, "Destination", PublishMessage.DestinationDescription, principal: true, required: true);
        MessagingDesigner.Configure(Body, 2, "Body", PublishMessage.BodyDescription, principal: true, required: true);
        MessagingDesigner.Configure(Key, 3, "Key", PublishMessage.KeyDescription);
        MessagingDesigner.Configure(MessageId, 4, "Message ID", PublishMessage.MessageIdDescription);
        MessagingDesigner.Configure(CorrelationId, 5, "Correlation ID", PublishMessage.CorrelationIdDescription);
        MessagingDesigner.Configure(ContentType, 6, "Content type", PublishMessage.ContentTypeDescription);
        MessagingDesigner.Configure(Headers, 7, "Headers", PublishMessage.HeadersDescription);
    }
}
