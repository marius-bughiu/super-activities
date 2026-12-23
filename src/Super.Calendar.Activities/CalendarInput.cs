using System.Activities;

namespace Super.Calendar.Activities;

/// <summary>The calendar input that all activities except Create Business Calendar share.</summary>
internal static class CalendarInput
{
    internal const string Description = "Calendar variable set by Create Business Calendar.";

    internal static BusinessCalendar Read(InArgument<BusinessCalendar> calendar, ActivityContext context) =>
        calendar.Get(context) ?? throw new InvalidOperationException(
            "The calendar is empty. Run Create Business Calendar first and pass its result.");
}
