using System.Activities;
using System.ComponentModel;

namespace Super.Calendar.Activities;

/// <summary>Checks whether a date is a working day and not a holiday.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Checks whether a date is a working day and not a holiday.")]
public sealed class IsBusinessDay : CodeActivity
{
    private const string DefaultDisplayName = "Is Business Day";
    internal const string DateDescription = "Date to check. DateTime.Now means the current date in the calendar's time zone.";
    internal const string ResultDescription = "True if the date is a business day.";

    /// <summary>Creates an Is Business Day activity.</summary>
    public IsBusinessDay() => DisplayName = DefaultDisplayName;

    /// <summary>Calendar variable set by Create Business Calendar.</summary>
    [RequiredArgument, Description(CalendarInput.Description)]
    public InArgument<BusinessCalendar> Calendar { get; set; } = new();

    /// <summary>Date to check.</summary>
    [RequiredArgument, Description(DateDescription)]
    public InArgument<DateTime> Date { get; set; } = new();

    /// <summary>True if the date is a business day.</summary>
    [Description(ResultDescription)]
    public OutArgument<bool>? Result { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context) =>
        Result?.Set(context, CalendarInput.Read(Calendar, context).IsBusinessDay(Date.Get(context)));
}
