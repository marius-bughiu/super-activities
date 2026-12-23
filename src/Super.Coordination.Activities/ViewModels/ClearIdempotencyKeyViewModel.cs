using System.Activities.DesignViewModels;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ClearIdempotencyKey"/>.</summary>
public sealed class ClearIdempotencyKeyViewModel : StepViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ClearIdempotencyKeyViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ClearIdempotencyKey.WasCleared"/>
    public DesignOutArgument<bool> WasCleared { get; set; } = new();

    /// <summary>Configures the result.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        CoordinationViewModel.Configure(WasCleared, 12, "Was cleared", ClearIdempotencyKey.WasClearedDescription);
    }
}
