using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Calendar.Activities.ViewModels;

/// <summary>Studio designer for <see cref="CalculateSlaDeadline"/>.</summary>
public sealed class CalculateSlaDeadlineViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public CalculateSlaDeadlineViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CalculateSlaDeadline.Calendar"/>
    public DesignInArgument<BusinessCalendar> Calendar { get; set; } = new();

    /// <inheritdoc cref="CalculateSlaDeadline.Start"/>
    public DesignInArgument<DateTime> Start { get; set; } = new();

    /// <inheritdoc cref="CalculateSlaDeadline.Duration"/>
    public DesignInArgument<TimeSpan> Duration { get; set; } = new();

    /// <inheritdoc cref="CalculateSlaDeadline.Result"/>
    public DesignOutArgument<DateTimeOffset> Result { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        CalendarDesigner.Initialize(DisplayName);
        CalendarDesigner.Configure(Calendar, 1, "Calendar", CalendarInput.Description, required: true);
        CalendarDesigner.Configure(Start, 2, "Start", CalculateSlaDeadline.StartDescription, required: true);
        CalendarDesigner.Configure(Duration, 3, "Duration", CalculateSlaDeadline.DurationDescription, required: true);
        CalendarDesigner.Configure(Result, 4, "Result", CalculateSlaDeadline.ResultDescription);
    }
}
