using System.Activities.DesignViewModels;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for <see cref="RateLimitScope"/>.</summary>
public sealed class RateLimitScopeViewModel : SharedStateScopeViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public RateLimitScopeViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="RateLimitScope.Resource"/>
    public DesignInArgument<string> Resource { get; set; } = new();
    /// <inheritdoc cref="RateLimitScope.Permits"/>
    public DesignInArgument<int> Permits { get; set; } = new();
    /// <inheritdoc cref="RateLimitScope.Interval"/>
    public DesignInArgument<TimeSpan> Interval { get; set; } = new();
    /// <inheritdoc cref="RateLimitScope.WaitTimeout"/>
    public DesignInArgument<TimeSpan> WaitTimeout { get; set; } = new();
    /// <inheritdoc cref="RateLimitScope.Burst"/>
    public DesignInArgument<int> Burst { get; set; } = new();

    /// <summary>Configures the limit and the wait.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        CoordinationViewModel.ConfigureResource(Resource, SharedState.LimitDescription);
        CoordinationViewModel.Configure(Permits, 2, "Permits", RateLimitScope.PermitsDescription);
        CoordinationViewModel.Configure(Interval, 3, "Interval", RateLimitScope.IntervalDescription);
        CoordinationViewModel.Configure(WaitTimeout, 12, "Wait timeout", RateLimitScope.WaitTimeoutDescription);
        CoordinationViewModel.Configure(Burst, 13, "Burst", RateLimitScope.BurstDescription);
        Permits.IsPrincipal = true;
        Interval.IsPrincipal = true;
    }
}
