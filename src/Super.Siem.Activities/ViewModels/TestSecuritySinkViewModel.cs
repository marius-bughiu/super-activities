using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Siem.Activities.ViewModels;

/// <summary>Studio designer for <see cref="TestSecuritySink"/>.</summary>
public sealed class TestSecuritySinkViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public TestSecuritySinkViewModel(IDesignServices services) : base(services) { }

    /// <summary>Display-only setup instructions for security events.</summary>
    public DesignProperty<string> Note { get; set; } = new();

    /// <inheritdoc cref="TestSecuritySink.Delivered"/>
    public DesignOutArgument<bool> Delivered { get; set; } = new();

    /// <inheritdoc />
    protected override void InitializeModel()
    {
        base.InitializeModel();
        SecurityDesigner.Initialize(DisplayName, Note);
        SecurityDesigner.Configure(Delivered, 1, "Delivered", TestSecuritySink.DeliveredDescription, principal: true);
    }
}
