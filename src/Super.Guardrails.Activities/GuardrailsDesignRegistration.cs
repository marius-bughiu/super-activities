using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;

namespace Super.Guardrails.Activities;

/// <summary>Registers offline guardrails in Studio Project Settings.</summary>
public sealed class GuardrailsDesignRegistration : IRegisterWorkflowDesignApi
{
    /// <summary>Adds settings for Check Output Policy.</summary>
    public void Initialize(IWorkflowDesignApi api)
    {
        var settings = api.Settings;
        var category = new SettingsCategory
        {
            Key = GuardrailsSettingKeys.Category,
            Header = "Super Guardrails",
            Description = "Offline checks on generated text."
        };
        settings.AddCategory(category);
        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = GuardrailsSettingKeys.OutputPolicy,
            Label = "Output policy",
            Description = "Enter JSON with maxLength, allowedDomains, allowedUrls or secretPatterns. " +
                "Blank allows up to 8192 UTF-16 units, checks for sensitive values and blocks links and domains.",
            DefaultValue = string.Empty,
            Validate = OutputPolicy.Validate
        });
    }
}
