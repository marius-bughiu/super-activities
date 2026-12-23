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
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
        Configure(ClearDisk, 1, "Clear Windows disk cache", ClearTokenCache.ClearDiskDescription, principal: true);
        Configure(Cleared, 2, "Cleared", ClearTokenCache.ClearedDescription, principal: true);
    }

    private static void Configure(DesignProperty property, int order, string label, string description, bool principal = false)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
        property.IsPrincipal = principal;
    }
}
