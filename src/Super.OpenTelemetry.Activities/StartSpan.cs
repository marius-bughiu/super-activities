using System.Activities;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Windows.Markup;
using Super.Extensions;

namespace Super.OpenTelemetry.Activities;

/// <summary>
/// Runs its steps in order within one named span. Spans of the steps are its children. If a step fails, the span has
/// the status Error and the exception continues unchanged. Without an active destination for spans only the steps run.
/// </summary>
[ContentProperty(nameof(Activities))]
[DisplayName(DefaultDisplayName)]
[Description("Runs its steps within a named span of the job's trace. A failed step gives the span the status Error.")]
public sealed class StartSpan : NativeActivity, ISpanScope
{
    private const string DefaultDisplayName = "Start Span";
    internal const string NameDescription = "Name of the span, such as Validate invoice. Use a small set of names and put variable data in attributes. An empty name uses the display name.";
    internal const string KindDescription = "What the span describes. Client calls another system and waits. Producer hands work over. Consumer processes it. Application Insights ignores the kind.";
    internal const string AttributesDescription = "Attributes of the span. Each row has a fixed name and a value expression. Keep sensitive data out of both.";
    internal const string ActivitiesDescription = "Steps to run in order within the span.";

    private readonly Variable<int> _index = new();
    private readonly CompletionCallback _next;

    /// <summary>Creates a span without steps.</summary>
    public StartSpan()
    {
        DisplayName = DefaultDisplayName;
        _next = Next;
    }

    /// <summary>Name of the span. An empty result uses the display name of this activity.</summary>
    [RequiredArgument]
    [Description(NameDescription)]
    public InArgument<string>? Name { get; set; }

    /// <summary>What the span describes.</summary>
    [Description(KindDescription)]
    public SpanKind Kind { get; set; }

    /// <summary>Attributes of the span. Each row has a fixed name and its own typed input expression.</summary>
    [Description(AttributesDescription)]
    [AllowNull]
    public Dictionary<string, InArgument> Attributes { get; set => field = value ?? new(); } = new();

    /// <summary>Steps to run in order within the span.</summary>
    [Description(ActivitiesDescription)]
    public Collection<Activity> Activities { get; } = new();

    /// <summary>Checks the attribute names and shares the workflow's configuration with Super Initialize.</summary>
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        var name = new RuntimeArgument(nameof(Name), typeof(string), ArgumentDirection.In, isRequired: true);
        metadata.Bind(Name, name);
        metadata.AddArgument(name);
        AttributeRows.Bind(Attributes, (value, row) => { metadata.Bind(value, row); metadata.AddArgument(row); }, metadata.AddValidationError);
        if (!Enum.IsDefined(Kind)) metadata.AddValidationError("Select a valid span kind.");
        if (Activities.Contains(null!)) metadata.AddValidationError("Start Span requires non-null steps.");
        metadata.SetChildrenCollection(Activities);
        metadata.AddImplementationVariable(_index);
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <summary>Requests the span and runs the steps, with or without a destination for spans.</summary>
    protected override void Execute(NativeActivityContext context)
    {
        // The runtime reports how this activity ends, so the span needs no code after the steps.
        CustomSpans.DispatcherFor(context)?.RequestSpan(this, context.ActivityInstanceId, new()
        {
            Name = Name?.Get(context),
            Kind = Kind,
            Attributes = AttributeRows.Read(Attributes, context),
        });
        if (Activities.Count > 0) context.ScheduleActivity(Activities[0], _next);
    }

    private void Next(NativeActivityContext context, ActivityInstance child)
    {
        if (context.IsCancellationRequested || child.State != ActivityInstanceState.Closed) return;
        int next = _index.Get(context) + 1;
        if (next >= Activities.Count) return;
        _index.Set(context, next);
        context.ScheduleActivity(Activities[next], _next);
    }
}
