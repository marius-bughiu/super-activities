using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Calendar.Activities.ViewModels;

/// <summary>Studio designer for <see cref="AddBusinessDays"/>.</summary>
public sealed class AddBusinessDaysViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public AddBusinessDaysViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="AddBusinessDays.Calendar"/>
    public DesignInArgument<BusinessCalendar> Calendar { get; set; } = new();

    /// <inheritdoc cref="AddBusinessDays.Date"/>
    public DesignInArgument<DateTime> Date { get; set; } = new();

    /// <inheritdoc cref="AddBusinessDays.Days"/>
    public DesignInArgument<int> Days { get; set; } = new();

    /// <inheritdoc cref="AddBusinessDays.Result"/>
    public DesignOutArgument<DateTime> Result { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        CalendarDesigner.Initialize(DisplayName);
        CalendarDesigner.Configure(Calendar, 1, "Calendar", CalendarInput.Description, required: true);
        CalendarDesigner.Configure(Date, 2, "Date", AddBusinessDays.DateDescription, required: true);
        CalendarDesigner.Configure(Days, 3, "Days", AddBusinessDays.DaysDescription, required: true);
        CalendarDesigner.Configure(Result, 4, "Result", AddBusinessDays.ResultDescription);
    }
}
