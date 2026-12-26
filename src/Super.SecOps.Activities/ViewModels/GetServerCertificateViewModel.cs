using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.SecOps.Activities.ViewModels;

/// <summary>Studio designer for <see cref="GetServerCertificate"/>.</summary>
public sealed class GetServerCertificateViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public GetServerCertificateViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="GetServerCertificate.Host"/>
    public DesignInArgument<string> Host { get; set; } = new();
    /// <inheritdoc cref="GetServerCertificate.Port"/>
    public DesignInArgument<int> Port { get; set; } = new();
    /// <inheritdoc cref="GetServerCertificate.ServerName"/>
    public DesignInArgument<string> ServerName { get; set; } = new();
    /// <inheritdoc cref="GetServerCertificate.Timeout"/>
    public DesignInArgument<TimeSpan> Timeout { get; set; } = new();
    /// <inheritdoc cref="GetServerCertificate.Certificate"/>
    public DesignOutArgument<CertificateInfo> Certificate { get; set; } = new();
    /// <inheritdoc cref="GetServerCertificate.IsValid"/>
    public DesignOutArgument<bool> IsValid { get; set; } = new();
    /// <inheritdoc cref="GetServerCertificate.Problems"/>
    public DesignOutArgument<CertificateProblems> Problems { get; set; } = new();

    /// <summary>Configures the inputs and outputs.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecOpsDesigner.Name(DisplayName);
        SecOpsDesigner.Configure(Host, 0, "Host", GetServerCertificate.HostDescription, required: true);
        SecOpsDesigner.Configure(Port, 1, "Port", GetServerCertificate.PortDescription);
        SecOpsDesigner.Configure(ServerName, 2, "Server name", GetServerCertificate.ServerNameDescription);
        SecOpsDesigner.Configure(Timeout, 3, "Timeout", GetServerCertificate.TimeoutDescription);
        SecOpsDesigner.Configure(Certificate, 4, "Certificate", GetServerCertificate.CertificateDescription, principal: true);
        SecOpsDesigner.Configure(IsValid, 5, "Is valid", GetServerCertificate.IsValidDescription, principal: true);
        SecOpsDesigner.Configure(Problems, 6, "Problems", GetServerCertificate.ProblemsDescription);
    }
}
