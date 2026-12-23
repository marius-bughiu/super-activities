using System.Activities.DesignViewModels;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for <see cref="EnsureSingleInstance"/>.</summary>
public sealed class EnsureSingleInstanceViewModel : CoordinationScopeViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public EnsureSingleInstanceViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="EnsureSingleInstance.WhenRunning"/>
    public DesignProperty<InstanceConflict> WhenRunning { get; set; } = new();
    /// <inheritdoc cref="EnsureSingleInstance.InstanceKey"/>
    public DesignInArgument<string> InstanceKey { get; set; } = new();
    /// <inheritdoc cref="EnsureSingleInstance.Entered"/>
    public DesignOutArgument<bool> Entered { get; set; } = new();

    /// <summary>Configures the choices for a second job and its result.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Configure(WhenRunning, 1, "When running", EnsureSingleInstance.WhenRunningDescription);
        WhenRunning.IsPrincipal = true;
        Choose(WhenRunning, static value => value.ToString());
        Configure(InstanceKey, 2, "Instance key", EnsureSingleInstance.InstanceKeyDescription);
        Configure(Entered, 14, "Entered", EnsureSingleInstance.EnteredDescription);
    }
}
