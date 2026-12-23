using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Calendar.Activities.ViewModels;

/// <summary>Studio designer for <see cref="IsWithinBusinessHours"/>.</summary>
public sealed class IsWithinBusinessHoursViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public IsWithinBusinessHoursViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="IsWithinBusinessHours.Calendar"/>
    public DesignInArgument<BusinessCalendar> Calendar { get; set; } = new();

    /// <inheritdoc cref="IsWithinBusinessHours.Time"/>
    public DesignInArgument<DateTime> Time { get; set; } = new();

    /// <inheritdoc cref="IsWithinBusinessHours.Result"/>
    public DesignOutArgument<bool> Result { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        CalendarDesigner.Initialize(DisplayName);
        CalendarDesigner.Configure(Calendar, 1, "Calendar", CalendarInput.Description, required: true);
        CalendarDesigner.Configure(Time, 2, "Time", IsWithinBusinessHours.TimeDescription, required: true);
        CalendarDesigner.Configure(Result, 3, "Result", IsWithinBusinessHours.ResultDescription);
    }
}
