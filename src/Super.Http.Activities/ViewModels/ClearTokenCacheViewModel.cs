using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Http.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ClearTokenCache"/>.</summary>
public sealed class ClearTokenCacheViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ClearTokenCacheViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ClearTokenCache.ClearDisk"/>
    public DesignInArgument<bool> ClearDisk { get; set; } = new();

    /// <inheritdoc cref="ClearTokenCache.Cleared"/>
    public DesignOutArgument<bool> Cleared { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        HttpDesigner.Initialize(DisplayName);
        HttpDesigner.Configure(ClearDisk, 1, "Clear Windows disk cache", ClearTokenCache.ClearDiskDescription, principal: true);
        HttpDesigner.Configure(Cleared, 2, "Cleared", ClearTokenCache.ClearedDescription, principal: true);
    }
}
