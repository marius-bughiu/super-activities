namespace Super.Governance.Activities;

/// <summary>Setting keys of AI usage metering. Studio and the running workflow share them.</summary>
public static class GovernanceSettingKeys
{
    /// <summary>Studio category for AI usage.</summary>
    public const string Category = "Super.Governance";

    /// <summary>JSON object with the budgets of this project. It can only tighten the operator's limit.</summary>
    public const string AiBudget = "Super.Governance.AiBudget";

    /// <summary>JSON object with activity types, connectors, agents and hosts to count, and their unit costs.</summary>
    public const string AiCatalog = "Super.Governance.AiCatalog";

    // These belong to the operator, so Studio does not show them.
    internal const string AiBudgetLimit = Super.Extensions.AiUsage.LimitKey;
    internal const string AiCatalogOverride = "Super.Governance.AiCatalogOverride";
    internal const string AiUsageDirectory = "Super.Governance.AiUsageDirectory";
}
