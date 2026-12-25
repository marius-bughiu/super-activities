using System.Activities.DesignViewModels;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for <see cref="CircuitBreakerScope"/>.</summary>
public sealed class CircuitBreakerScopeViewModel : SharedStateScopeViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public CircuitBreakerScopeViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CircuitBreakerScope.Resource"/>
    public DesignInArgument<string> Resource { get; set; } = new();
    /// <inheritdoc cref="CircuitBreakerScope.FailureThreshold"/>
    public DesignInArgument<int> FailureThreshold { get; set; } = new();
    /// <inheritdoc cref="CircuitBreakerScope.BreakDuration"/>
    public DesignInArgument<TimeSpan> BreakDuration { get; set; } = new();
    /// <inheritdoc cref="CircuitBreakerScope.FailureWindow"/>
    public DesignInArgument<TimeSpan> FailureWindow { get; set; } = new();
    /// <inheritdoc cref="CircuitBreakerScope.LeaseDuration"/>
    public DesignInArgument<TimeSpan> LeaseDuration { get; set; } = new();
    /// <inheritdoc cref="CircuitBreakerScope.CountOn"/>
    public DesignInArgument<string> CountOn { get; set; } = new();
    /// <inheritdoc cref="CircuitBreakerScope.NeverCountOn"/>
    public DesignInArgument<string> NeverCountOn { get; set; } = new();

    /// <summary>Configures when the circuit opens and which exceptions count.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        CoordinationViewModel.ConfigureResource(Resource, SharedState.CircuitDescription);
        CoordinationViewModel.Configure(FailureThreshold, 2, "Failure threshold", CircuitBreakerScope.FailureThresholdDescription);
        CoordinationViewModel.Configure(BreakDuration, 3, "Break duration", CircuitBreakerScope.BreakDurationDescription);
        CoordinationViewModel.Configure(FailureWindow, 12, "Failure window", CircuitBreakerScope.FailureWindowDescription);
        CoordinationViewModel.Configure(LeaseDuration, 13, "Lease duration", CircuitBreakerScope.LeaseDurationDescription);
        CoordinationViewModel.Configure(CountOn, 14, "Count on", CircuitBreakerScope.CountOnDescription);
        CoordinationViewModel.Configure(NeverCountOn, 15, "Never count on", CircuitBreakerScope.NeverCountOnDescription);
        FailureThreshold.IsPrincipal = true;
        BreakDuration.IsPrincipal = true;
    }
}
