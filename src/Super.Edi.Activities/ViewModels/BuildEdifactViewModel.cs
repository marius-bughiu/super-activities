using System.Activities.DesignViewModels;

namespace Super.Edi.Activities.ViewModels;

/// <summary>Studio designer for <see cref="BuildEdifact"/>.</summary>
public sealed class BuildEdifactViewModel : BuildEdiViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public BuildEdifactViewModel(IDesignServices services) : base(services) { }
}
