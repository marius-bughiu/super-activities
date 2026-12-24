using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.DataProtection.Activities.ViewModels;

/// <summary>Studio designer for <see cref="RedactText"/>.</summary>
public sealed class RedactTextViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public RedactTextViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="RedactText.Text"/>
    public DesignInArgument<string> Text { get; set; } = new();

    /// <inheritdoc cref="RedactText.RedactedText"/>
    public DesignOutArgument<string> RedactedText { get; set; } = new();

    /// <inheritdoc cref="RedactText.Detectors"/>
    public DesignInArgument<string[]> Detectors { get; set; } = new();

    /// <inheritdoc cref="RedactText.Patterns"/>
    public DesignInArgument<string[]> Patterns { get; set; } = new();

    /// <inheritdoc cref="RedactText.Findings"/>
    public DesignOutArgument<SensitiveFinding[]> Findings { get; set; } = new();

    /// <summary>Shows the inputs and the result on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DataProtectionDesigner.Initialize(DisplayName);
        DataProtectionDesigner.Configure(Text, 1, "Text", RedactText.TextDescription, required: true);
        DataProtectionDesigner.Configure(RedactedText, 2, "Redacted text", RedactText.RedactedTextDescription, principal: true);
        DataProtectionDesigner.Configure(Detectors, 3, "Detectors", RedactText.DetectorsDescription);
        DataProtectionDesigner.Configure(Patterns, 4, "Patterns", RedactText.PatternsDescription);
        DataProtectionDesigner.Configure(Findings, 5, "Findings", RedactText.FindingsDescription);
    }
}
