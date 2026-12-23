using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Siem.Activities;

/// <summary>Writes a fixed test event to every configured security destination and waits for the result.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Writes a fixed test event to every configured security destination and reports the result.")]
public sealed class TestSecuritySink : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Test Security Sink";
    internal const string DeliveredDescription = "True when every destination in the Super.Siem settings wrote the test event. Registered sinks only confirm that they queued it.";

    /// <summary>Creates a Test Security Sink activity.</summary>
    public TestSecuritySink() => DisplayName = DefaultDisplayName;

    /// <summary>True when every configured destination wrote the event and registered sinks queued it.</summary>
    [Description(DeliveredDescription)]
    public OutArgument<bool>? Delivered { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        bool delivered = SecurityEventForwarder.Test(context);
        Delivered?.Set(context, delivered);
    }
}
