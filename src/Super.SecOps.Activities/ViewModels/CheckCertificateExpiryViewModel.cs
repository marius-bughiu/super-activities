using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Data;

namespace Super.SecOps.Activities.ViewModels;

/// <summary>Studio designer for <see cref="CheckCertificateExpiry"/>.</summary>
public sealed class CheckCertificateExpiryViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public CheckCertificateExpiryViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CheckCertificateExpiry.Certificates"/>
    public DesignInArgument<object> Certificates { get; set; } = new();
    /// <inheritdoc cref="CheckCertificateExpiry.WarningDays"/>
    public DesignInArgument<int> WarningDays { get; set; } = new();
    /// <inheritdoc cref="CheckCertificateExpiry.Expiring"/>
    public DesignOutArgument<CertificateInfo[]> Expiring { get; set; } = new();
    /// <inheritdoc cref="CheckCertificateExpiry.Table"/>
    public DesignOutArgument<DataTable> Table { get; set; } = new();

    /// <summary>Configures the inputs and outputs.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecOpsDesigner.Name(DisplayName);
        SecOpsDesigner.Configure(Certificates, 0, "Certificates", CheckCertificateExpiry.CertificatesDescription, required: true);
        SecOpsDesigner.Configure(WarningDays, 1, "Warning days", CheckCertificateExpiry.WarningDaysDescription, principal: true);
        SecOpsDesigner.Configure(Expiring, 2, "Expiring", CheckCertificateExpiry.ExpiringDescription, principal: true);
        SecOpsDesigner.Configure(Table, 3, "Table", CheckCertificateExpiry.TableDescription);
    }
}
