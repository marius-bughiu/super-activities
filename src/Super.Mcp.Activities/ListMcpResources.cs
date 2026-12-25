using System.Activities;
using System.ComponentModel;

namespace Super.Mcp.Activities;

/// <summary>Lists the resources of the server.</summary>
[DisplayName(Name)]
[Description("Lists the resources of an MCP server.")]
public sealed class ListMcpResources : McpActivity
{
    private const string Name = "List MCP Resources";
    internal const string ResourcesDescription = "Addresses, names and types of the resources. Templates for further addresses are not in the list.";

    /// <summary>Creates a List MCP Resources activity.</summary>
    public ListMcpResources() => DisplayName = Name;

    /// <summary>The resources of the server.</summary>
    [Description(ResourcesDescription)]
    public OutArgument<McpResource[]>? Resources { get; set; }

    private protected override McpCall Prepare(NativeActivityContext context, McpConnection connection) =>
        new("resources/list", (trace, cancellation) => connection.Session.ListAsync("resources/list", "resources", trace, cancellation));

    private protected override void Complete(NativeActivityContext context, McpConnection connection, McpCall call) =>
        Resources?.Set(context, call.Results!.Select(item => McpResource.Read(item) ?? throw McpSession.Invalid(call.Method)).ToArray());
}
