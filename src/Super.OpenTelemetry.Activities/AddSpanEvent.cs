using System.Activities;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Super.Extensions;

namespace Super.OpenTelemetry.Activities;

/// <summary>
/// Adds a named event with the current time to the innermost Start Span around this step, or to the span of the job
/// without one. The step has no span of its own. Without an active destination for spans it does nothing.
/// </summary>
[DisplayName(DefaultDisplayName)]
[Description("Adds a named event with the current time to the current span. The step has no span of its own.")]
public sealed class AddSpanEvent : CodeActivity, ISpanStep, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Add Span Event";
    internal const string EventNameDescription = "Name of the event, such as Approval requested. Put variable data in attributes. An empty name adds no event.";
    internal const string AttributesDescription = "Optional attributes of the event. Each row has a fixed name and a value expression. Keep sensitive data out of both.";

    /// <summary>Creates the activity without attributes.</summary>
    public AddSpanEvent() => DisplayName = DefaultDisplayName;

    /// <summary>Name of the event. An empty result adds no event.</summary>
    [RequiredArgument]
    [Description(EventNameDescription)]
    public InArgument<string>? EventName { get; set; }

    /// <summary>Attributes of the event. Each row has a fixed name and its own typed input expression.</summary>
    [Description(AttributesDescription)]
    [AllowNull]
    public Dictionary<string, InArgument> Attributes { get; set => field = value ?? new(); } = new();

    /// <summary>Checks the attribute names and shares the workflow's configuration with Super Initialize.</summary>
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        var name = new RuntimeArgument(nameof(EventName), typeof(string), ArgumentDirection.In, isRequired: true);
        metadata.Bind(EventName, name);
        metadata.AddArgument(name);
        AttributeRows.Bind(Attributes, (value, row) => { metadata.Bind(value, row); metadata.AddArgument(row); }, metadata.AddValidationError);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <summary>Requests the event. It never fails the job.</summary>
    protected override void Execute(CodeActivityContext context) =>
        CustomSpans.DispatcherFor(context)?.RequestSpan(this, context.ActivityInstanceId, new()
        {
            Name = EventName?.Get(context),
            Attributes = AttributeRows.Read(Attributes, context),
            IsEvent = true,
        });
}
