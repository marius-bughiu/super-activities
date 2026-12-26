using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security.Cryptography.X509Certificates;

namespace Super.SecOps.Activities.ViewModels;

/// <summary>Studio designer for <see cref="GetCertificatesFromStore"/>.</summary>
public sealed class GetCertificatesFromStoreViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public GetCertificatesFromStoreViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="GetCertificatesFromStore.Location"/>
    public DesignProperty<StoreLocation> Location { get; set; } = new();
    /// <inheritdoc cref="GetCertificatesFromStore.Store"/>
    public DesignInArgument<string> Store { get; set; } = new();
    /// <inheritdoc cref="GetCertificatesFromStore.Certificates"/>
    public DesignOutArgument<CertificateInfo[]> Certificates { get; set; } = new();

    /// <summary>Configures the inputs and outputs.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecOpsDesigner.Name(DisplayName);
        SecOpsDesigner.Configure(Location, 0, "Location", GetCertificatesFromStore.LocationDescription, principal: true);
        SecOpsDesigner.Configure(Store, 1, "Store", GetCertificatesFromStore.StoreDescription, principal: true);
        SecOpsDesigner.Configure(Certificates, 2, "Certificates", GetCertificatesFromStore.CertificatesDescription, principal: true);
        Location.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        Location.ConfigureDataSource(static source => source
            .WithId(static location => location.ToString())
            .WithLabel(static location => location == StoreLocation.LocalMachine ? "Local machine" : "Current user")
            .WithData([StoreLocation.LocalMachine, StoreLocation.CurrentUser]));
    }
}
