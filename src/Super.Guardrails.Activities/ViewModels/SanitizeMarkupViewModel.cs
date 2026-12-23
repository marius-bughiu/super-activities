using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Guardrails.Activities.ViewModels;

/// <summary>Studio designer for <see cref="SanitizeMarkup"/>.</summary>
public sealed class SanitizeMarkupViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public SanitizeMarkupViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="SanitizeMarkup.Text"/>
    public DesignInArgument<string> Text { get; set; } = new();

    /// <inheritdoc cref="SanitizeMarkup.PlainText"/>
    public DesignOutArgument<string> PlainText { get; set; } = new();

    /// <summary>Shows the markup and plain text output on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        GuardrailsDesigner.Initialize(DisplayName, Text, SanitizeMarkup.TextDescription);
        GuardrailsDesigner.Configure(PlainText, 1, "Plain text", SanitizeMarkup.PlainTextDescription, principal: true);
    }
}
