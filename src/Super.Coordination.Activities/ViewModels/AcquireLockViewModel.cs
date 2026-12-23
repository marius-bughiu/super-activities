using System.Activities.DesignViewModels;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for <see cref="AcquireLock"/>.</summary>
public sealed class AcquireLockViewModel : CoordinationViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public AcquireLockViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="AcquireLock.Resource"/>
    public DesignInArgument<string> Resource { get; set; } = new();
    /// <inheritdoc cref="AcquireLock.Handle"/>
    public DesignOutArgument<LockHandle?> Handle { get; set; } = new();

    /// <summary>Configures the resource editor and the handle for Release Lock.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        ConfigureResource(Resource);
        Configure(Handle, 2, "Handle", AcquireLock.HandleDescription);
        Handle.IsPrincipal = true;
        Handle.IsRequired = true;
    }
}
