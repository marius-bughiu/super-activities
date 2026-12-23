using System.Activities;
using System.ComponentModel;

namespace Super.Calendar.Activities;

/// <summary>Finds the next business day after a date.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Finds the next business day after a date. Can return the date itself.")]
public sealed class GetNextBusinessDay : CodeActivity
{
    private const string DefaultDisplayName = "Get Next Business Day";
    internal const string DateDescription = "Date to start from.";
    internal const string IncludeDateDescription = "Return the date itself if it is a business day. Off by default.";
    internal const string ResultDescription = "The business day at midnight.";

    /// <summary>Creates a Get Next Business Day activity.</summary>
    public GetNextBusinessDay() => DisplayName = DefaultDisplayName;

    /// <summary>Calendar variable set by Create Business Calendar.</summary>
    [RequiredArgument, Description(CalendarInput.Description)]
    public InArgument<BusinessCalendar> Calendar { get; set; } = new();

    /// <summary>Date to start from.</summary>
    [RequiredArgument, Description(DateDescription)]
    public InArgument<DateTime> Date { get; set; } = new();

    /// <summary>Return the date itself if it is a business day.</summary>
    [Description(IncludeDateDescription)]
    public InArgument<bool>? IncludeDate { get; set; } = new();

    /// <summary>The business day at midnight.</summary>
    [Description(ResultDescription)]
    public OutArgument<DateTime>? Result { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context) => Result?.Set(context,
        CalendarInput.Read(Calendar, context).GetNextBusinessDay(Date.Get(context), IncludeDate?.Get(context) ?? false));
}
