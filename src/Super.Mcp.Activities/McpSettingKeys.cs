namespace Super.Mcp.Activities;

/// <summary>Stable keys for the MCP project settings. Studio and the resolver use the same keys.</summary>
public static class McpSettingKeys
{
    /// <summary>Studio category for MCP.</summary>
    public const string Category = "Super.Mcp";

    /// <summary>JSON list of the servers and tools that workflows may use. Blank allows none.</summary>
    public const string AllowedServers = "Super.Mcp.AllowedServers";
}
