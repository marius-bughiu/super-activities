using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Mcp.Activities;

/// <summary>Lists the tools of the server, including those that the project does not allow.</summary>
[DisplayName(Name)]
[Description("Lists the tools of an MCP server.")]
public sealed class ListMcpTools : McpActivity
{
    private const string Name = "List MCP Tools";
    internal const string ToolsDescription = "Names, descriptions and schemas of the tools, and whether the project allows each one.";

    /// <summary>Creates a List MCP Tools activity.</summary>
    public ListMcpTools() => DisplayName = Name;

    /// <summary>The tools of the server, and whether the project allows each one.</summary>
    [Description(ToolsDescription)]
    public OutArgument<McpTool[]>? Tools { get; set; }

    private protected override McpCall Prepare(NativeActivityContext context, McpConnection connection) =>
        new("tools/list", (trace, cancellation) => connection.Session.ListAsync("tools/list", "tools", trace, cancellation));

    private protected override void Complete(NativeActivityContext context, McpConnection connection, McpCall call)
    {
        var invalid = connection.Session.InvalidTools;
        if (invalid.Count > 0)
            SuperExtensions.LogDiagnostic(context, "SUPER-D028", $"The MCP server {connection.Target.Label} describes {invalid.Count} tools with invalid " +
                "rules for HTTP headers. The list leaves them out, as the specification demands: " + string.Join(", ", invalid.Take(10).Select(McpPolicy.Printable)));
        Tools?.Set(context, call.Results!.Select(tool => McpTool.Read(tool, name => connection.Policy.Allows(connection.Target, name))
            ?? throw McpSession.Invalid(call.Method)).ToArray());
    }
}
