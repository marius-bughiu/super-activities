using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Calendar.Activities.ViewModels;

/// <summary>Studio designer for <see cref="CountBusinessDays"/>.</summary>
public sealed class CountBusinessDaysViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public CountBusinessDaysViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CountBusinessDays.Calendar"/>
    public DesignInArgument<BusinessCalendar> Calendar { get; set; } = new();

    /// <inheritdoc cref="CountBusinessDays.StartDate"/>
    public DesignInArgument<DateTime> StartDate { get; set; } = new();

    /// <inheritdoc cref="CountBusinessDays.EndDate"/>
    public DesignInArgument<DateTime> EndDate { get; set; } = new();

    /// <inheritdoc cref="CountBusinessDays.Result"/>
    public DesignOutArgument<int> Result { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        CalendarDesigner.Initialize(DisplayName);
        CalendarDesigner.Configure(Calendar, 1, "Calendar", CalendarInput.Description, required: true);
        CalendarDesigner.Configure(StartDate, 2, "Start date", CountBusinessDays.StartDateDescription, required: true);
        CalendarDesigner.Configure(EndDate, 3, "End date", CountBusinessDays.EndDateDescription, required: true);
        CalendarDesigner.Configure(Result, 4, "Result", CountBusinessDays.ResultDescription);
    }
}
