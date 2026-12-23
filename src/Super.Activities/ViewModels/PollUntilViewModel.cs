using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using static Super.Activities.ViewModels.ScopeDesign;

namespace Super.Activities.ViewModels;

/// <summary>Studio designer for the polling scope, its value, condition and wait policy.</summary>
/// <typeparam name="T">Type of the value that the scope checks and returns.</typeparam>
public sealed class PollUntilViewModel<T> : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public PollUntilViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="PollUntil{T}.Body"/>
    public DesignProperty<ActivityAction> Body { get; set; } = new();
    /// <inheritdoc cref="PollUntil{T}.Value"/>
    public DesignProperty<Activity<T>> Value { get; set; } = new();
    /// <inheritdoc cref="PollUntil{T}.Condition"/>
    public DesignProperty<Activity<bool>> Condition { get; set; } = new();
    /// <inheritdoc cref="PollUntil{T}.Timeout"/>
    public DesignInArgument<TimeSpan> Timeout { get; set; } = new();
    /// <inheritdoc cref="PollUntil{T}.Strategy"/>
    public DesignProperty<BackoffStrategy> Strategy { get; set; } = new();
    /// <inheritdoc cref="PollUntil{T}.InitialDelay"/>
    public DesignInArgument<TimeSpan> InitialDelay { get; set; } = new();
    /// <inheritdoc cref="PollUntil{T}.MaxDelay"/>
    public DesignInArgument<TimeSpan> MaxDelay { get; set; } = new();
    /// <inheritdoc cref="PollUntil{T}.NotReadyOn"/>
    public DesignInArgument<string> NotReadyOn { get; set; } = new();
    /// <inheritdoc cref="PollUntil{T}.ThrowOnTimeout"/>
    public DesignInArgument<bool> ThrowOnTimeout { get; set; } = new();
    /// <inheritdoc cref="PollUntil{T}.IncludeLastValue"/>
    public DesignInArgument<bool> IncludeLastValue { get; set; } = new();
    /// <inheritdoc cref="PollUntil{T}.Result"/>
    public DesignOutArgument<T> Result { get; set; } = new();
    /// <inheritdoc cref="PollUntil{T}.Attempts"/>
    public DesignOutArgument<int> Attempts { get; set; } = new();
    /// <inheritdoc cref="PollUntil{T}.Elapsed"/>
    public DesignOutArgument<TimeSpan> Elapsed { get; set; } = new();
    /// <inheritdoc cref="PollUntil{T}.TimedOut"/>
    public DesignOutArgument<bool> TimedOut { get; set; } = new();

    /// <summary>Configures the scope editors, strategy choices and property help.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this polling scope in the workflow.";

        ConfigureEditor(Body, 0, "Body", PollUntil<T>.BodyDescription, ViewModelWidgetType.Container);
        Body.IsRequired = true;
        ConfigureEditor(Value, 1, "Value", PollUntil<T>.ValueDescription, ViewModelWidgetType.Input);
        Value.IsRequired = true;
        ConfigureEditor(Condition, 2, "Condition", PollUntil<T>.ConditionDescription, ViewModelWidgetType.Input);
        Condition.IsRequired = true;

        Configure(Timeout, 3, "Timeout", PollUntil<T>.TimeoutDescription);
        ConfigureStrategy(Strategy, 4);
        Configure(InitialDelay, 5, "Initial delay", PollUntil<T>.InitialDelayDescription);
        Configure(MaxDelay, 6, "Maximum delay", RetryWithBackoff.MaxDelayDescription);
        Configure(NotReadyOn, 7, "Not ready on", PollUntil<T>.NotReadyOnDescription);
        Configure(ThrowOnTimeout, 8, "Throw on timeout", PollUntil<T>.ThrowOnTimeoutDescription);
        Configure(IncludeLastValue, 9, "Include last value", PollUntil<T>.IncludeLastValueDescription);
        Configure(Result, 10, "Result", PollUntil<T>.ResultDescription);
        Configure(Attempts, 11, "Attempts", PollUntil<T>.AttemptsDescription);
        Configure(Elapsed, 12, "Elapsed", PollUntil<T>.ElapsedDescription);
        Configure(TimedOut, 13, "Timed out", PollUntil<T>.TimedOutDescription);
    }
}
