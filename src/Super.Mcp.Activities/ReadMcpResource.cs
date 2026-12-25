using System.Activities;
using System.ComponentModel;

namespace Super.Mcp.Activities;

/// <summary>Reads one resource of the server.</summary>
[DisplayName(Name)]
[Description("Reads a resource of an MCP server.")]
public sealed class ReadMcpResource : McpActivity
{
    private const string Name = "Read MCP Resource";
    internal const string UriDescription = "Address of the resource, from List MCP Resources or the documentation of the server.";
    internal const string TextDescription = "All text of the resource, one part per line. It comes from the server, so do not trust it.";
    internal const string ContentsDescription = "The parts of the resource with their types, as text or as bytes.";

    /// <summary>Creates a Read MCP Resource activity.</summary>
    public ReadMcpResource() => DisplayName = Name;

    /// <summary>Address of the resource.</summary>
    [RequiredArgument]
    [Description(UriDescription)]
    public InArgument<string> Uri { get; set; } = new();

    /// <summary>All text of the resource, one part per line.</summary>
    [Description(TextDescription)]
    public OutArgument<string>? Text { get; set; }

    /// <summary>The parts of the resource with their types.</summary>
    [Description(ContentsDescription)]
    public OutArgument<McpResourceContent[]>? Contents { get; set; }

    private protected override McpCall Prepare(NativeActivityContext context, McpConnection connection)
    {
        var uri = Uri.Get(context);
        if (string.IsNullOrWhiteSpace(uri)) throw new McpException($"'{DisplayName}' needs the address of a resource.");
        return new("resources/read", async (trace, cancellation) =>
            [await connection.Session.RequestAsync("resources/read", new() { ["uri"] = uri }, uri, trace, cancellation).ConfigureAwait(false)]) { Input = uri };
    }

    private protected override void Complete(NativeActivityContext context, McpConnection connection, McpCall call)
    {
        var parts = (call.Result.Items("contents") ?? throw McpSession.Invalid(call.Method))
            .Select(part => McpResourceContent.Read(part) ?? throw McpSession.Invalid(call.Method)).ToArray();
        call.Record.Output = string.Join("\n", parts.Select(part => part.Text ?? Convert.ToBase64String(part.Data!)));
        Text?.Set(context, string.Join("\n", parts.Select(part => part.Text).Where(text => text != null)));
        Contents?.Set(context, parts);
    }
}
