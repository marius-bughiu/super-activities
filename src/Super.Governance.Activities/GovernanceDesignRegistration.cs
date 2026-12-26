using Super.Shared;
using UiPath.Studio.Activities.Api;
using UiPath.Studio.Activities.Api.Settings;

namespace Super.Governance.Activities;

/// <summary>Registers the AI usage settings in Studio Project Settings.</summary>
public sealed class GovernanceDesignRegistration : IRegisterWorkflowDesignApi
{
    /// <summary>Adds the budget and the catalog. The machine's operator owns the limit, which Studio does not show.</summary>
    public void Initialize(IWorkflowDesignApi api) => Register(api.Settings);

    internal static void Register(IActivitiesSettingsService settings)
    {
        var category = new SettingsCategory
        {
            Key = GovernanceSettingKeys.Category,
            Header = "Super AI Usage",
            Description = "What Super counts as AI use, and how much of it this project allows. The counts are estimates and not billing data."
        };
        settings.AddCategory(category);
        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = GovernanceSettingKeys.AiBudget,
            Label = "AI budget",
            Description = "JSON object such as {\"job\": {\"calls\": 20}}, or asset:Name. Measures are calls, tokens, units and cost, for a job or " +
                "a process and day. A limit of the operator still applies. Get AI Usage Summary, the MCP activities and Run Coding Agent can stop a workflow at the budget. Blank sets no budget.",
            DefaultValue = string.Empty,
            Validate = Validate
        });
        settings.AddSetting(category, new SingleValueEditorDescription<string>
        {
            Key = GovernanceSettingKeys.AiCatalog,
            Label = "AI catalog",
            Description = "JSON object with more activities, connectors, agents and hosts to count and their unit costs, or asset:Name. " +
                "Blank uses the lists of the package.",
            DefaultValue = string.Empty,
            Validate = AiCatalog.Validate
        });
    }

    private static string Validate(string? text)
    {
        if (text != null && Super.Extensions.RedactionSettings.IsAsset(text)) return string.Empty;
        try { AiBudgets.Parse(text); return string.Empty; }
        catch (FormatException ex) { return ex.Message; }
    }
}
