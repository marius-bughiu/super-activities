using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Calendar.Activities.ViewModels;

/// <summary>Studio designer for <see cref="GetNextCronOccurrence"/>.</summary>
public sealed class GetNextCronOccurrenceViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public GetNextCronOccurrenceViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="GetNextCronOccurrence.Calendar"/>
    public DesignInArgument<BusinessCalendar> Calendar { get; set; } = new();

    /// <inheritdoc cref="GetNextCronOccurrence.Expression"/>
    public DesignInArgument<string> Expression { get; set; } = new();

    /// <inheritdoc cref="GetNextCronOccurrence.After"/>
    public DesignInArgument<DateTime> After { get; set; } = new();

    /// <inheritdoc cref="GetNextCronOccurrence.BusinessDaysOnly"/>
    public DesignInArgument<bool> BusinessDaysOnly { get; set; } = new();

    /// <inheritdoc cref="GetNextCronOccurrence.Result"/>
    public DesignOutArgument<DateTimeOffset> Result { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        CalendarDesigner.Initialize(DisplayName);
        CalendarDesigner.Configure(Calendar, 1, "Calendar", CalendarInput.Description, required: true);
        CalendarDesigner.Configure(Expression, 2, "Cron expression", GetNextCronOccurrence.ExpressionDescription, required: true);
        CalendarDesigner.Configure(After, 3, "After", GetNextCronOccurrence.AfterDescription, required: true);
        CalendarDesigner.Configure(BusinessDaysOnly, 4, "Business days only", GetNextCronOccurrence.BusinessDaysOnlyDescription);
        CalendarDesigner.Configure(Result, 5, "Result", GetNextCronOccurrence.ResultDescription);
    }
}
