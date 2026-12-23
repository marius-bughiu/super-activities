using System.Activities;
using System.ComponentModel;

namespace Super.Calendar.Activities;

/// <summary>Finds the next time that matches a cron expression in the calendar's time zone.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Finds the next time that matches a cron expression in the calendar's time zone. Can skip holidays and days off.")]
public sealed class GetNextCronOccurrence : CodeActivity
{
    private const string DefaultDisplayName = "Get Next Cron Occurrence";
    internal const string ExpressionDescription = "Five fields that start with minutes, or six that start with seconds, such as 0 9 * * MON-FRI.";
    internal const string AfterDescription = "The result is later than this time, such as DateTime.Now. A value without a time zone is read in the calendar's time zone.";
    internal const string BusinessDaysOnlyDescription = "Skip matches on holidays and days off. Business hours do not matter. Off by default.";
    internal const string ResultDescription = "The next match with the offset of the calendar's time zone.";

    /// <summary>Creates a Get Next Cron Occurrence activity.</summary>
    public GetNextCronOccurrence() => DisplayName = DefaultDisplayName;

    /// <summary>Calendar variable set by Create Business Calendar.</summary>
    [RequiredArgument, Description(CalendarInput.Description)]
    public InArgument<BusinessCalendar> Calendar { get; set; } = new();

    /// <summary>Cron expression with five fields, or with six fields if it starts with seconds.</summary>
    [RequiredArgument, Description(ExpressionDescription)]
    public InArgument<string> Expression { get; set; } = new();

    /// <summary>The result is later than this time.</summary>
    [RequiredArgument, Description(AfterDescription)]
    public InArgument<DateTime> After { get; set; } = new();

    /// <summary>Skip matches on holidays and days off.</summary>
    [Description(BusinessDaysOnlyDescription)]
    public InArgument<bool>? BusinessDaysOnly { get; set; } = new();

    /// <summary>The next match with the offset of the calendar's time zone.</summary>
    [Description(ResultDescription)]
    public OutArgument<DateTimeOffset>? Result { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context) => Result?.Set(context, CalendarInput.Read(Calendar, context)
        .GetNextOccurrence(Expression.Get(context), After.Get(context), BusinessDaysOnly?.Get(context) ?? false));
}
