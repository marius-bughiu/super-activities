using System.Activities;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Super.Extensions;

namespace Super.Siem.Activities;

/// <summary>Offers a named business event to the configured security destinations.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Records a named business event at the configured security destinations.")]
public sealed class SendSecurityEvent : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Send Security Event";
    internal const string EventNameDescription = "Required fixed label, such as AccessApproved. Use letters, digits, underscores and hyphens. Keep personal data and secrets out.";
    internal const string PropertiesDescription = "Optional details. Each row has a fixed key and a value expression. Only keys that the Super.Siem.Properties setting allows are recorded.";
    internal const string AcceptedDescription = "True when a destination accepted the event into its queue. Delivery can still fail.";

    /// <summary>Creates a Send Security Event activity.</summary>
    public SendSecurityEvent() => DisplayName = DefaultDisplayName;

    /// <summary>Fixed label that identifies the business event.</summary>
    [RequiredArgument]
    [Description(EventNameDescription)]
    public InArgument<string> EventName { get; set; } = new();

    /// <summary>Optional details. Each row has a fixed key and its own typed input expression. Keys outside the configured allow-list are left out.</summary>
    [Description(PropertiesDescription)]
    [AllowNull]
    public Dictionary<string, InArgument> EventProperties { get; set => field = value ?? new(); } = new();

    /// <summary>True when a destination accepted the event into its queue.</summary>
    [Description(AcceptedDescription)]
    public OutArgument<bool>? Accepted { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata) => Bind(metadata, EventName, EventProperties, Accepted);

    // Send Splunk Event has the same arguments.
    internal static void Bind(CodeActivityMetadata metadata, InArgument<string> eventName,
        Dictionary<string, InArgument> eventProperties, OutArgument<bool>? result)
    {
        var name = new RuntimeArgument(nameof(EventName), typeof(string), ArgumentDirection.In, isRequired: true);
        metadata.Bind(eventName, name);
        metadata.AddArgument(name);
        var accepted = new RuntimeArgument(nameof(Accepted), typeof(bool), ArgumentDirection.Out);
        metadata.Bind(result, accepted);
        metadata.AddArgument(accepted);
        // As in Track Event, a row can have the name of an argument.
        foreach (var (key, value) in eventProperties)
        {
            if (value == null)
            {
                metadata.AddValidationError("Each Event Properties row needs a value expression.");
                continue;
            }
            var row = new RuntimeArgument($"EventProperties[{key}]", value.ArgumentType, ArgumentDirection.In);
            metadata.Bind(value, row);
            metadata.AddArgument(row);
        }
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        bool accepted = SecurityEventForwarder.Send(context, EventName.Get(context),
            EventProperties.ToDictionary(row => row.Key, row => (object?)row.Value.Get(context)));
        Accepted?.Set(context, accepted);
    }
}
