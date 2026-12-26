using System.Activities.DesignViewModels;

namespace Super.Edi.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ParseEdifact"/>.</summary>
public sealed class ParseEdifactViewModel : ParseEdiViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ParseEdifactViewModel(IDesignServices services) : base(services) { }
}
