using System.Activities;
using System.ComponentModel;

namespace Super.Calendar.Activities;

/// <summary>Moves a date by a number of business days.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Moves a date by a number of business days. Skips holidays and days off.")]
public sealed class AddBusinessDays : CodeActivity
{
    private const string DefaultDisplayName = "Add Business Days";
    internal const string DateDescription = "Start date. It does not count as one of the days and can be a day off.";
    internal const string DaysDescription = "Number of business days. A negative number moves back. Zero returns the start date, even on a holiday.";
    internal const string ResultDescription = "The resulting date at midnight.";

    /// <summary>Creates an Add Business Days activity.</summary>
    public AddBusinessDays() => DisplayName = DefaultDisplayName;

    /// <summary>Calendar variable set by Create Business Calendar.</summary>
    [RequiredArgument, Description(CalendarInput.Description)]
    public InArgument<BusinessCalendar> Calendar { get; set; } = new();

    /// <summary>Start date. It does not count as one of the days.</summary>
    [RequiredArgument, Description(DateDescription)]
    public InArgument<DateTime> Date { get; set; } = new();

    /// <summary>Number of business days. A negative number moves back.</summary>
    [RequiredArgument, Description(DaysDescription)]
    public InArgument<int> Days { get; set; } = new();

    /// <summary>The resulting date at midnight.</summary>
    [Description(ResultDescription)]
    public OutArgument<DateTime>? Result { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context) =>
        Result?.Set(context, CalendarInput.Read(Calendar, context).AddBusinessDays(Date.Get(context), Days.Get(context)));
}
