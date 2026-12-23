using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.SecOps.Activities.ViewModels;

/// <summary>Studio designer for <see cref="NormalizeUrl"/>.</summary>
public sealed class NormalizeUrlViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public NormalizeUrlViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="NormalizeUrl.Url"/>
    public DesignInArgument<string> Url { get; set; } = new();
    /// <inheritdoc cref="NormalizeUrl.RemoveFragment"/>
    public DesignInArgument<bool> RemoveFragment { get; set; } = new();
    /// <inheritdoc cref="NormalizeUrl.SuffixListPath"/>
    public DesignInArgument<string> SuffixListPath { get; set; } = new();
    /// <inheritdoc cref="NormalizeUrl.IsValid"/>
    public DesignOutArgument<bool> IsValid { get; set; } = new();
    /// <inheritdoc cref="NormalizeUrl.NormalizedUrl"/>
    public DesignOutArgument<string> NormalizedUrl { get; set; } = new();
    /// <inheritdoc cref="NormalizeUrl.Host"/>
    public DesignOutArgument<string> Host { get; set; } = new();
    /// <inheritdoc cref="NormalizeUrl.RegistrableDomain"/>
    public DesignOutArgument<string> RegistrableDomain { get; set; } = new();

    /// <summary>Configures the inputs and outputs.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecOpsDesigner.Name(DisplayName);
        SecOpsDesigner.Configure(Url, 0, "URL", NormalizeUrl.UrlDescription, required: true);
        SecOpsDesigner.Configure(RemoveFragment, 1, "Remove fragment", NormalizeUrl.RemoveFragmentDescription);
        SecOpsDesigner.Configure(SuffixListPath, 2, "Public Suffix List file", ExtractIocs.SuffixListPathDescription);
        SecOpsDesigner.Configure(IsValid, 3, "Is valid", NormalizeUrl.IsValidDescription);
        SecOpsDesigner.Configure(NormalizedUrl, 4, "Normalized URL", NormalizeUrl.NormalizedUrlDescription, principal: true);
        SecOpsDesigner.Configure(Host, 5, "Host", NormalizeUrl.HostDescription);
        SecOpsDesigner.Configure(RegistrableDomain, 6, "Registrable domain", NormalizeUrl.RegistrableDomainDescription);
    }
}
