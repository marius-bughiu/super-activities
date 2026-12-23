using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;

namespace Super.Calendar.Activities.ViewModels;

/// <summary>Studio designer for <see cref="CreateBusinessCalendar"/>.</summary>
public sealed class CreateBusinessCalendarViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public CreateBusinessCalendarViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CreateBusinessCalendar.TimeZone"/>
    public DesignInArgument<string> TimeZone { get; set; } = new();

    /// <inheritdoc cref="CreateBusinessCalendar.BusinessHours"/>
    public DesignInArgument<string> BusinessHours { get; set; } = new();

    /// <inheritdoc cref="CreateBusinessCalendar.HolidayFile"/>
    public DesignInArgument<string> HolidayFile { get; set; } = new();

    /// <inheritdoc cref="CreateBusinessCalendar.HolidayTable"/>
    public DesignInArgument<DataTable> HolidayTable { get; set; } = new();

    /// <inheritdoc cref="CreateBusinessCalendar.HolidayText"/>
    public DesignInArgument<string> HolidayText { get; set; } = new();

    /// <inheritdoc cref="CreateBusinessCalendar.HolidayDates"/>
    public DesignInArgument<IEnumerable<DateTime>> HolidayDates { get; set; } = new();

    /// <inheritdoc cref="CreateBusinessCalendar.HolidayColumn"/>
    public DesignInArgument<string> HolidayColumn { get; set; } = new();

    /// <inheritdoc cref="CreateBusinessCalendar.DateFormat"/>
    public DesignInArgument<string> DateFormat { get; set; } = new();

    /// <inheritdoc cref="CreateBusinessCalendar.Calendar"/>
    public DesignOutArgument<BusinessCalendar> Calendar { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        CalendarDesigner.Initialize(DisplayName);
        CalendarDesigner.Configure(TimeZone, 1, "Time zone", CreateBusinessCalendar.TimeZoneDescription, required: true);
        CalendarDesigner.Configure(BusinessHours, 2, "Business hours", CreateBusinessCalendar.BusinessHoursDescription, required: true);
        CalendarDesigner.Configure(HolidayFile, 3, "Holiday file", CreateBusinessCalendar.HolidayFileDescription);
        CalendarDesigner.Configure(HolidayTable, 4, "Holiday table", CreateBusinessCalendar.HolidayTableDescription);
        CalendarDesigner.Configure(HolidayText, 5, "Holiday text", CreateBusinessCalendar.HolidayTextDescription, principal: false);
        CalendarDesigner.Configure(HolidayDates, 6, "Holiday dates", CreateBusinessCalendar.HolidayDatesDescription, principal: false);
        CalendarDesigner.Configure(HolidayColumn, 7, "Holiday column", CreateBusinessCalendar.HolidayColumnDescription, principal: false);
        CalendarDesigner.Configure(DateFormat, 8, "Date format", CreateBusinessCalendar.DateFormatDescription, principal: false);
        CalendarDesigner.Configure(Calendar, 9, "Calendar", CreateBusinessCalendar.CalendarDescription);
    }
}
