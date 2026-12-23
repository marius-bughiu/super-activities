namespace Super.Guardrails.Activities;

/// <summary>Project setting keys shared by Studio and the running workflow.</summary>
public static class GuardrailsSettingKeys
{
    /// <summary>Studio category for offline guardrails.</summary>
    public const string Category = "Super.Guardrails";

    /// <summary>JSON limits, approved destinations and additional secret patterns for Check Output Policy.</summary>
    public const string OutputPolicy = "Super.Guardrails.OutputPolicy";
}
