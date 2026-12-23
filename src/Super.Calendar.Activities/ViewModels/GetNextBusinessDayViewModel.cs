using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Calendar.Activities.ViewModels;

/// <summary>Studio designer for <see cref="GetNextBusinessDay"/>.</summary>
public sealed class GetNextBusinessDayViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public GetNextBusinessDayViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="GetNextBusinessDay.Calendar"/>
    public DesignInArgument<BusinessCalendar> Calendar { get; set; } = new();

    /// <inheritdoc cref="GetNextBusinessDay.Date"/>
    public DesignInArgument<DateTime> Date { get; set; } = new();

    /// <inheritdoc cref="GetNextBusinessDay.IncludeDate"/>
    public DesignInArgument<bool> IncludeDate { get; set; } = new();

    /// <inheritdoc cref="GetNextBusinessDay.Result"/>
    public DesignOutArgument<DateTime> Result { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        CalendarDesigner.Initialize(DisplayName);
        CalendarDesigner.Configure(Calendar, 1, "Calendar", CalendarInput.Description, required: true);
        CalendarDesigner.Configure(Date, 2, "Date", GetNextBusinessDay.DateDescription, required: true);
        CalendarDesigner.Configure(IncludeDate, 3, "Include date", GetNextBusinessDay.IncludeDateDescription);
        CalendarDesigner.Configure(Result, 4, "Result", GetNextBusinessDay.ResultDescription);
    }
}
