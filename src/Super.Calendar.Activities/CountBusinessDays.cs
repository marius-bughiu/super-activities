using System.Activities;
using System.ComponentModel;

namespace Super.Calendar.Activities;

/// <summary>Counts the business days after a start date up to and including an end date.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Counts the business days after a start date up to and including an end date.")]
public sealed class CountBusinessDays : CodeActivity
{
    private const string DefaultDisplayName = "Count Business Days";
    internal const string StartDateDescription = "Date before the first counted day. It does not count itself.";
    internal const string EndDateDescription = "Last date. It counts if it is a business day.";
    internal const string ResultDescription = "Number of business days. Negative if the end date lies before the start date.";

    /// <summary>Creates a Count Business Days activity.</summary>
    public CountBusinessDays() => DisplayName = DefaultDisplayName;

    /// <summary>Calendar variable set by Create Business Calendar.</summary>
    [RequiredArgument, Description(CalendarInput.Description)]
    public InArgument<BusinessCalendar> Calendar { get; set; } = new();

    /// <summary>Date before the first counted day.</summary>
    [RequiredArgument, Description(StartDateDescription)]
    public InArgument<DateTime> StartDate { get; set; } = new();

    /// <summary>Last date. It counts if it is a business day.</summary>
    [RequiredArgument, Description(EndDateDescription)]
    public InArgument<DateTime> EndDate { get; set; } = new();

    /// <summary>Number of business days. Negative if the end date lies before the start date.</summary>
    [Description(ResultDescription)]
    public OutArgument<int>? Result { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context) =>
        Result?.Set(context, CalendarInput.Read(Calendar, context).CountBusinessDays(StartDate.Get(context), EndDate.Get(context)));
}
