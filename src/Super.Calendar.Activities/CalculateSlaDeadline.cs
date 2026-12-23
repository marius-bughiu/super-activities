using System.Activities;
using System.ComponentModel;

namespace Super.Calendar.Activities;

/// <summary>Adds business time to a start time. Time outside the business hours does not count.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Adds business time to a start time. Time outside the business hours does not count.")]
public sealed class CalculateSlaDeadline : CodeActivity
{
    private const string DefaultDisplayName = "Calculate SLA Deadline";
    internal const string StartDescription = "Start time, such as DateTime.Now. A value without a time zone is read in the calendar's time zone.";
    internal const string DurationDescription = "Business time to add, such as 08:00:00 for eight hours.";
    internal const string ResultDescription = "The deadline with the offset of the calendar's time zone.";

    /// <summary>Creates a Calculate SLA Deadline activity.</summary>
    public CalculateSlaDeadline() => DisplayName = DefaultDisplayName;

    /// <summary>Calendar variable set by Create Business Calendar.</summary>
    [RequiredArgument, Description(CalendarInput.Description)]
    public InArgument<BusinessCalendar> Calendar { get; set; } = new();

    /// <summary>Start time. A value without a time zone is read in the calendar's time zone.</summary>
    [RequiredArgument, Description(StartDescription)]
    public InArgument<DateTime> Start { get; set; } = new();

    /// <summary>Business time to add.</summary>
    [RequiredArgument, Description(DurationDescription)]
    public InArgument<TimeSpan> Duration { get; set; } = new();

    /// <summary>The deadline with the offset of the calendar's time zone.</summary>
    [Description(ResultDescription)]
    public OutArgument<DateTimeOffset>? Result { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context) =>
        Result?.Set(context, CalendarInput.Read(Calendar, context).CalculateDeadline(Start.Get(context), Duration.Get(context)));
}
