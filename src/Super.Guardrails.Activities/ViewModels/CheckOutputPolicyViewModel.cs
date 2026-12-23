using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Guardrails.Activities.ViewModels;

/// <summary>Studio designer for <see cref="CheckOutputPolicy"/>.</summary>
public sealed class CheckOutputPolicyViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public CheckOutputPolicyViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CheckOutputPolicy.Text"/>
    public DesignInArgument<string> Text { get; set; } = new();

    /// <inheritdoc cref="CheckOutputPolicy.Allowed"/>
    public DesignOutArgument<bool> Allowed { get; set; } = new();

    /// <inheritdoc cref="CheckOutputPolicy.Violations"/>
    public DesignOutArgument<string[]> Violations { get; set; } = new();

    /// <summary>Shows the text and policy decision on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        GuardrailsDesigner.Initialize(DisplayName, Text, CheckOutputPolicy.TextDescription);
        GuardrailsDesigner.Configure(Allowed, 1, "Allowed", CheckOutputPolicy.AllowedDescription, principal: true);
        GuardrailsDesigner.Configure(Violations, 2, "Violations", CheckOutputPolicy.ViolationsDescription);
    }
}
