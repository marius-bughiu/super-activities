using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Guardrails.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ScreenPromptInjection"/>.</summary>
public sealed class ScreenPromptInjectionViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ScreenPromptInjectionViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ScreenPromptInjection.Text"/>
    public DesignInArgument<string> Text { get; set; } = new();

    /// <inheritdoc cref="ScreenPromptInjection.Classifier"/>
    public DesignInArgument<IPromptClassifier> Classifier { get; set; } = new();

    /// <inheritdoc cref="ScreenPromptInjection.Flagged"/>
    public DesignOutArgument<bool> Flagged { get; set; } = new();

    /// <inheritdoc cref="ScreenPromptInjection.Score"/>
    public DesignOutArgument<double> Score { get; set; } = new();

    /// <inheritdoc cref="ScreenPromptInjection.MatchedRules"/>
    public DesignOutArgument<string[]> MatchedRules { get; set; } = new();

    /// <summary>Shows the text and screening verdict on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        GuardrailsDesigner.Initialize(DisplayName, Text, ScreenPromptInjection.TextDescription);
        GuardrailsDesigner.Configure(Classifier, 1, "Classifier", ScreenPromptInjection.ClassifierDescription);
        GuardrailsDesigner.Configure(Flagged, 2, "Flagged", ScreenPromptInjection.FlaggedDescription, principal: true);
        GuardrailsDesigner.Configure(Score, 3, "Score", ScreenPromptInjection.ScoreDescription);
        GuardrailsDesigner.Configure(MatchedRules, 4, "Matched rules", ScreenPromptInjection.MatchedRulesDescription);
    }
}
