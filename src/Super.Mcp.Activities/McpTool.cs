using System.Text.Json;

namespace Super.Mcp.Activities;

/// <summary>A tool as its server describes it. Do not trust the texts, also not when you pass them to a model.</summary>
public sealed class McpTool
{
    private McpTool(JsonElement tool, string name) => (Name, Title, Description, InputSchema, OutputSchema) =
        (name, tool.Text("title"), tool.Text("description"), tool.Json("inputSchema"), tool.Json("outputSchema"));

    /// <summary>Name for Call MCP Tool. It is case-sensitive.</summary>
    public string Name { get; }
    /// <summary>Name for people, if there is one.</summary>
    public string? Title { get; }
    /// <summary>What the server says about the tool.</summary>
    public string? Description { get; }
    /// <summary>JSON schema of the arguments.</summary>
    public string? InputSchema { get; }
    /// <summary>JSON schema of the structured content, if the server promises one.</summary>
    public string? OutputSchema { get; }
    /// <summary>Whether the allow-list of the project names this tool.</summary>
    public bool IsAllowed { get; private init; }

    internal static McpTool? Read(JsonElement tool, Func<string, bool> allows) =>
        tool.Text("name") is { Length: > 0 } name ? new(tool, name) { IsAllowed = allows(name) } : null;
}
