using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Activities.ViewModels;

/// <summary>Studio designer for the retry scope, its child workflows and retry policy.</summary>
public sealed class RetryWithBackoffViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public RetryWithBackoffViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="RetryWithBackoff.Body"/>
    public DesignProperty<ActivityAction> Body { get; set; } = new();
    /// <inheritdoc cref="RetryWithBackoff.Condition"/>
    public DesignProperty<Activity<bool>> Condition { get; set; } = new();
    /// <inheritdoc cref="RetryWithBackoff.BeforeRetry"/>
    public DesignProperty<ActivityAction> BeforeRetry { get; set; } = new();
    /// <inheritdoc cref="RetryWithBackoff.MaxAttempts"/>
    public DesignInArgument<int> MaxAttempts { get; set; } = new();
    /// <inheritdoc cref="RetryWithBackoff.Strategy"/>
    public DesignProperty<BackoffStrategy> Strategy { get; set; } = new();
    /// <inheritdoc cref="RetryWithBackoff.InitialDelay"/>
    public DesignInArgument<TimeSpan> InitialDelay { get; set; } = new();
    /// <inheritdoc cref="RetryWithBackoff.MaxDelay"/>
    public DesignInArgument<TimeSpan> MaxDelay { get; set; } = new();
    /// <inheritdoc cref="RetryWithBackoff.Deadline"/>
    public DesignInArgument<TimeSpan> Deadline { get; set; } = new();
    /// <inheritdoc cref="RetryWithBackoff.RetryOn"/>
    public DesignInArgument<string> RetryOn { get; set; } = new();
    /// <inheritdoc cref="RetryWithBackoff.NeverRetryOn"/>
    public DesignInArgument<string> NeverRetryOn { get; set; } = new();
    /// <inheritdoc cref="RetryWithBackoff.StopOnBusinessException"/>
    public DesignInArgument<bool> StopOnBusinessException { get; set; } = new();
    /// <inheritdoc cref="RetryWithBackoff.ContinueOnError"/>
    public DesignInArgument<bool> ContinueOnError { get; set; } = new();
    /// <inheritdoc cref="RetryWithBackoff.Attempts"/>
    public DesignOutArgument<int> Attempts { get; set; } = new();
    /// <inheritdoc cref="RetryWithBackoff.LastException"/>
    public DesignOutArgument<Exception?> LastException { get; set; } = new();

    /// <summary>Configures the scope editors, strategy choices and property help.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this retry scope in the workflow.";

        Configure(Body, 0, "Body", RetryWithBackoff.BodyDescription);
        Body.IsRequired = true;
        Body.IsPrincipal = true;
        Body.Widget = new DefaultWidget { Type = ViewModelWidgetType.Container };
        Configure(Condition, 1, "Condition", RetryWithBackoff.ConditionDescription);
        Condition.IsPrincipal = true;
        Condition.Widget = new DefaultWidget { Type = ViewModelWidgetType.Input };
        Configure(BeforeRetry, 2, "Before retry", RetryWithBackoff.BeforeRetryDescription);
        BeforeRetry.IsPrincipal = true;
        BeforeRetry.Widget = new DefaultWidget { Type = ViewModelWidgetType.Container };

        Configure(MaxAttempts, 3, "Maximum attempts", RetryWithBackoff.MaxAttemptsDescription);
        Configure(Strategy, 4, "Strategy", RetryWithBackoff.StrategyDescription);
        Strategy.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        Strategy.ConfigureDataSource(source => source
            .WithId(value => value.ToString())
            .WithLabel(value => value == BackoffStrategy.DecorrelatedJitter ? "Decorrelated jitter" : value.ToString())
            .WithData(Enum.GetValues<BackoffStrategy>()));
        Configure(InitialDelay, 5, "Initial delay", RetryWithBackoff.InitialDelayDescription);
        Configure(MaxDelay, 6, "Maximum delay", RetryWithBackoff.MaxDelayDescription);
        Configure(Deadline, 7, "Deadline", RetryWithBackoff.DeadlineDescription);
        Configure(RetryOn, 8, "Retry on", RetryWithBackoff.RetryOnDescription);
        Configure(NeverRetryOn, 9, "Never retry on", RetryWithBackoff.NeverRetryOnDescription);
        Configure(StopOnBusinessException, 10, "Stop on business exception", RetryWithBackoff.StopOnBusinessExceptionDescription);
        Configure(ContinueOnError, 11, "Continue on error", RetryWithBackoff.ContinueOnErrorDescription);
        Configure(Attempts, 12, "Attempts", RetryWithBackoff.AttemptsDescription);
        Configure(LastException, 13, "Last exception", RetryWithBackoff.LastExceptionDescription);
    }

    private static void Configure(DesignProperty property, int order, string label, string description)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
    }
}
