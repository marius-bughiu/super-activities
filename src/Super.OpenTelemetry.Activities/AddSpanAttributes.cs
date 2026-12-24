using System.Activities;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Super.Extensions;

namespace Super.OpenTelemetry.Activities;

/// <summary>
/// Adds attributes to the innermost Start Span around this step or to the span of the job. The step has no span of
/// its own. Without an active destination for spans it does nothing.
/// </summary>
[DisplayName(DefaultDisplayName)]
[Description("Adds attributes to the current span or to the span of the job. The step has no span of its own.")]
public sealed class AddSpanAttributes : CodeActivity, ISpanStep, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Add Span Attributes";
    internal const string AttributesDescription = "Attributes to add. Each row has a fixed name and a value expression. The last value of a name wins. Keep sensitive data out of both.";
    internal const string TargetDescription = "Current is the innermost Start Span around this step, or the job without one. Root is the job.";

    /// <summary>Creates the activity without attributes.</summary>
    public AddSpanAttributes() => DisplayName = DefaultDisplayName;

    /// <summary>Attributes to add. Each row has a fixed name and its own typed input expression.</summary>
    [Description(AttributesDescription)]
    [AllowNull]
    public Dictionary<string, InArgument> Attributes { get; set => field = value ?? new(); } = new();

    /// <summary>The span to change.</summary>
    [Description(TargetDescription)]
    public SpanTarget Target { get; set; }

    /// <summary>Checks the attribute names and shares the workflow's configuration with Super Initialize.</summary>
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        AttributeRows.Bind(Attributes, (value, row) => { metadata.Bind(value, row); metadata.AddArgument(row); }, metadata.AddValidationError);
        if (!Enum.IsDefined(Target)) metadata.AddValidationError("Select Current or Root as the target.");
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <summary>Requests the change. It never fails the job.</summary>
    protected override void Execute(CodeActivityContext context) =>
        CustomSpans.DispatcherFor(context)?.RequestSpan(this, context.ActivityInstanceId, new()
        {
            Attributes = AttributeRows.Read(Attributes, context),
            OnRoot = Target == SpanTarget.Root,
        });
}
