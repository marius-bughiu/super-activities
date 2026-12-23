using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ReleaseLock"/>.</summary>
public sealed class ReleaseLockViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ReleaseLockViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ReleaseLock.Handle"/>
    public DesignInArgument<LockHandle?> Handle { get; set; } = new();
    /// <inheritdoc cref="ReleaseLock.WasHeld"/>
    public DesignOutArgument<bool> WasHeld { get; set; } = new();

    /// <summary>Configures the handle and its result.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this activity in the workflow and the job log.";
        CoordinationViewModel.Configure(Handle, 0, "Handle", ReleaseLock.HandleDescription);
        Handle.IsPrincipal = true;
        Handle.IsRequired = true;
        CoordinationViewModel.Configure(WasHeld, 1, "Was held", ReleaseLock.WasHeldDescription);
    }
}
