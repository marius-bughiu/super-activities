using System.Activities;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Super.Extensions;

namespace Super.Siem.Activities;

/// <summary>Offers a named business event to the Splunk destination alone, optionally with an index and source type of its own.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Sends a named business event to the Splunk instance that the machine's operator configured.")]
public sealed class SendSplunkEvent : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Send Splunk Event";
    internal const string IndexDescription = "Optional index for this event. The token must allow it. Leave empty for the index in the machine's settings.";
    internal const string SourceTypeDescription = "Optional source type for this event. Leave empty for the source type in the machine's settings.";
    internal const string AcceptedDescription = "True when the event is in the queue for Splunk. Delivery can still fail.";

    /// <summary>Creates a Send Splunk Event activity.</summary>
    public SendSplunkEvent() => DisplayName = DefaultDisplayName;

    /// <summary>Fixed label that identifies the business event.</summary>
    [RequiredArgument]
    [Description(SendSecurityEvent.EventNameDescription)]
    public InArgument<string> EventName { get; set; } = new();

    /// <summary>Optional details. Each row has a fixed key and its own typed input expression. Keys outside the configured allow-list are left out.</summary>
    [Description(SendSecurityEvent.PropertiesDescription)]
    [AllowNull]
    public Dictionary<string, InArgument> EventProperties { get; set => field = value ?? new(); } = new();

    /// <summary>Optional index that replaces the one in the machine's settings for this event.</summary>
    [Description(IndexDescription)]
    public InArgument<string>? Index { get; set; } = new();

    /// <summary>Optional source type that replaces the one in the machine's settings for this event.</summary>
    [Description(SourceTypeDescription)]
    public InArgument<string>? SourceType { get; set; } = new();

    /// <summary>True when the event is in the queue for Splunk.</summary>
    [Description(AcceptedDescription)]
    public OutArgument<bool>? Accepted { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        SendSecurityEvent.Bind(metadata, EventName, EventProperties, Accepted);
        foreach (var (name, value) in new[] { (nameof(Index), Index), (nameof(SourceType), SourceType) })
        {
            var argument = new RuntimeArgument(name, typeof(string), ArgumentDirection.In);
            metadata.Bind(value, argument);
            metadata.AddArgument(argument);
        }
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
        bool accepted = SecurityEventForwarder.Send(context, EventName.Get(context),
            EventProperties.ToDictionary(row => row.Key, row => (object?)row.Value.Get(context)),
            new SplunkTarget(Text(Index?.Get(context)), Text(SourceType?.Get(context))));
        Accepted?.Set(context, accepted);
    }
}
