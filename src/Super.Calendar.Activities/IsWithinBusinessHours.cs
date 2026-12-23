using System.Activities;
using System.ComponentModel;

namespace Super.Calendar.Activities;

/// <summary>Checks whether a time falls into the business hours.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Checks whether a time falls into the business hours of a business day.")]
public sealed class IsWithinBusinessHours : CodeActivity
{
    private const string DefaultDisplayName = "Is Within Business Hours";
    internal const string TimeDescription = "Time to check, such as DateTime.Now. A value without a time zone is read in the calendar's time zone.";
    internal const string ResultDescription = "True from the opening time until right before the closing time.";

    /// <summary>Creates an Is Within Business Hours activity.</summary>
    public IsWithinBusinessHours() => DisplayName = DefaultDisplayName;

    /// <summary>Calendar variable set by Create Business Calendar.</summary>
    [RequiredArgument, Description(CalendarInput.Description)]
    public InArgument<BusinessCalendar> Calendar { get; set; } = new();

    /// <summary>Time to check. A value without a time zone is read in the calendar's time zone.</summary>
    [RequiredArgument, Description(TimeDescription)]
    public InArgument<DateTime> Time { get; set; } = new();

    /// <summary>True from the opening time until right before the closing time.</summary>
    [Description(ResultDescription)]
    public OutArgument<bool>? Result { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context) =>
        Result?.Set(context, CalendarInput.Read(Calendar, context).IsWithinBusinessHours(Time.Get(context)));
}
