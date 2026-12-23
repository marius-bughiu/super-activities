using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Guardrails.Activities.ViewModels;

/// <summary>Studio designer for <see cref="WrapUntrustedText"/>.</summary>
public sealed class WrapUntrustedTextViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public WrapUntrustedTextViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="WrapUntrustedText.Text"/>
    public DesignInArgument<string> Text { get; set; } = new();

    /// <inheritdoc cref="WrapUntrustedText.WrappedText"/>
    public DesignOutArgument<string> WrappedText { get; set; } = new();

    /// <summary>Shows the input and wrapped text on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        GuardrailsDesigner.Initialize(DisplayName, Text, WrapUntrustedText.TextDescription);
        GuardrailsDesigner.Configure(WrappedText, 1, "Wrapped text", WrapUntrustedText.WrappedTextDescription, principal: true);
    }
}
