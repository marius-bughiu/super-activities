using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Siem.Activities;

/// <summary>Offers a named business event to the configured security destinations.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Records a named business event at the configured security destinations.")]
public sealed class SendSecurityEvent : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Send Security Event";
    internal const string EventNameDescription = "Required fixed label, such as AccessApproved. Use letters, digits, underscores and hyphens. Keep personal data and secrets out.";
    internal const string PropertiesDescription = "Optional names and simple values. Only names that the Super.Siem.Properties setting allows are recorded.";
    internal const string AcceptedDescription = "True when a destination accepted the event into its queue. Delivery can still fail.";

    /// <summary>Creates a Send Security Event activity.</summary>
    public SendSecurityEvent() => DisplayName = DefaultDisplayName;

    /// <summary>Fixed label that identifies the business event.</summary>
    [RequiredArgument]
    [Description(EventNameDescription)]
    public InArgument<string> EventName { get; set; } = new();

    /// <summary>Optional values. Names outside the configured allow-list are left out.</summary>
    [Description(PropertiesDescription)]
    public InArgument<Dictionary<string, object>>? EventProperties { get; set; } = new();

    /// <summary>True when a destination accepted the event into its queue.</summary>
    [Description(AcceptedDescription)]
    public OutArgument<bool>? Accepted { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        bool accepted = SecurityEventForwarder.Send(context, EventName.Get(context), EventProperties?.Get(context));
        Accepted?.Set(context, accepted);
    }
}
