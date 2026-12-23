using System.Activities;
using System.ComponentModel;
using System.Data;

namespace Super.Calendar.Activities;

/// <summary>
/// Creates the calendar that the other calendar activities use. All holiday inputs are optional and add up.
/// </summary>
[DisplayName(DefaultDisplayName)]
[Description("Creates the calendar of working days, business hours and holidays that the other calendar activities use.")]
public sealed class CreateBusinessCalendar : CodeActivity
{
    private const string DefaultDisplayName = "Create Business Calendar";
    internal const string TimeZoneDescription = "Time zone of the business hours, such as Europe/Berlin or W. Europe Standard Time.";
    internal const string BusinessHoursDescription = "Working days and their hours, such as Mon-Fri 09:00-17:00; Sat 10:00-14:00.";
    internal const string HolidayFileDescription = "Full path of an iCalendar (.ics) or CSV file with holidays.";
    internal const string HolidayTableDescription = "Table with one holiday per row, such as the output of Read Range.";
    internal const string HolidayTextDescription = "Holidays as iCalendar or CSV text or as the JSON of one Orchestrator calendar, such as a downloaded response.";
    internal const string HolidayDatesDescription = "Holidays as a collection of dates.";
    internal const string HolidayColumnDescription = "Date column of the table or CSV. Defaults to Date or ExcludedDate, otherwise the first column.";
    internal const string DateFormatDescription = ".NET format of text dates in the table or CSV, such as dd.MM.yyyy. Defaults to dates such as 2026-12-25.";
    internal const string CalendarDescription = "The calendar. Keep it in a variable and pass it to the other calendar activities.";

    /// <summary>Creates a Create Business Calendar activity.</summary>
    public CreateBusinessCalendar() => DisplayName = DefaultDisplayName;

    /// <summary>Time zone of the business hours, as an IANA or Windows ID.</summary>
    [RequiredArgument, Description(TimeZoneDescription)]
    public InArgument<string> TimeZone { get; set; } = new();

    /// <summary>Working days and their hours, such as <c>Mon-Fri 09:00-17:00; Sat 10:00-14:00</c>.</summary>
    [RequiredArgument, Description(BusinessHoursDescription)]
    public InArgument<string> BusinessHours { get; set; } = new();

    /// <summary>Full path of an iCalendar or CSV file with holidays.</summary>
    [Description(HolidayFileDescription)]
    public InArgument<string>? HolidayFile { get; set; } = new();

    /// <summary>Table with one holiday per row.</summary>
    [Description(HolidayTableDescription)]
    public InArgument<DataTable>? HolidayTable { get; set; } = new();

    /// <summary>Holidays as iCalendar or CSV text or as the JSON of one Orchestrator calendar.</summary>
    [Description(HolidayTextDescription)]
    public InArgument<string>? HolidayText { get; set; } = new();

    /// <summary>Holidays as a collection of dates.</summary>
    [Description(HolidayDatesDescription)]
    public InArgument<IEnumerable<DateTime>>? HolidayDates { get; set; } = new();

    /// <summary>Date column of the table or CSV.</summary>
    [Description(HolidayColumnDescription)]
    public InArgument<string>? HolidayColumn { get; set; } = new();

    /// <summary>.NET format of text dates in the table or CSV.</summary>
    [Description(DateFormatDescription)]
    public InArgument<string>? DateFormat { get; set; } = new();

    /// <summary>The calendar for the other activities.</summary>
    [Description(CalendarDescription)]
    public OutArgument<BusinessCalendar>? Calendar { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        string? column = HolidayColumn?.Get(context), format = DateFormat?.Get(context);
        IEnumerable<DateTime> holidays =
        [
            .. Supplied(HolidayFile, "Holiday file") is { } file ? HolidayReader.ReadFile(file, column, format) : [],
            .. Supplied(HolidayTable, "Holiday table") is { } table ? HolidayReader.ReadTable(table, column, format) : [],
            .. Supplied(HolidayText, "Holiday text") is { } text ? HolidayReader.ReadText(text, column, format) : [],
            .. Supplied(HolidayDates, "Holiday dates") ?? []
        ];
        Calendar?.Set(context, new BusinessCalendar(TimeZone.Get(context), BusinessHours.Get(context), holidays));

        // An empty variable usually means that a download or an earlier step failed. Its holidays must not go missing.
        T? Supplied<T>(InArgument<T>? input, string label) where T : class
        {
            var value = input?.Get(context);
            if ((object?)value is not (null or "")) return value;
            return input?.Expression == null ? null : throw new InvalidOperationException(
                $"{label} is set but its value is empty. Clear the property if the calendar has no such holidays.");
        }
    }
}
