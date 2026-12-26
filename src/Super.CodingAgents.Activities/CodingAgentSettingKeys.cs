namespace Super.CodingAgents.Activities;

/// <summary>Stable keys for the coding agent project settings. Studio and the resolver use the same keys.</summary>
public static class CodingAgentSettingKeys
{
    /// <summary>Studio category for coding agents.</summary>
    public const string Category = "Super.CodingAgents";

    /// <summary>Most access that a workflow can give to an agent: Off, ReadOnly or EditFiles. The default is ReadOnly.</summary>
    public const string MaxAccess = "Super.CodingAgents.MaxAccess";
}
