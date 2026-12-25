using System.Activities;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Super.Mcp.Activities;

/// <summary>Gets a prompt template of the server, filled with arguments.</summary>
[DisplayName(Name)]
[Description("Gets a prompt of an MCP server, filled with arguments.")]
public sealed class GetMcpPrompt : McpActivity
{
    private const string Name = "Get MCP Prompt";
    internal const string PromptDescription = "Name of the prompt. It is case-sensitive.";
    internal const string ArgumentsDescription = "Texts for the placeholders of the prompt.";
    internal const string TextDescription = "All text of the messages, one message per line. It comes from the server, so do not trust it.";
    internal const string MessagesDescription = "The messages with their roles.";

    /// <summary>Creates a Get MCP Prompt activity.</summary>
    public GetMcpPrompt() => DisplayName = Name;

    /// <summary>Name of the prompt. It is case-sensitive.</summary>
    [RequiredArgument]
    [Description(PromptDescription)]
    public InArgument<string> Prompt { get; set; } = new();

    /// <summary>Texts for the placeholders of the prompt.</summary>
    [Description(ArgumentsDescription)]
    public InArgument<Dictionary<string, string>>? Arguments { get; set; } = new();

    /// <summary>All text of the messages, one message per line.</summary>
    [Description(TextDescription)]
    public OutArgument<string>? Text { get; set; }

    /// <summary>The messages with their roles.</summary>
    [Description(MessagesDescription)]
    public OutArgument<McpPromptMessage[]>? Messages { get; set; }

    private protected override McpCall Prepare(NativeActivityContext context, McpConnection connection)
    {
        var name = Prompt.Get(context);
        if (string.IsNullOrWhiteSpace(name)) throw new McpException($"'{DisplayName}' needs the name of a prompt.");
        var arguments = new JsonObject();
        foreach (var (key, value) in Arguments?.Get(context) ?? []) arguments[key] = value;
        var parameters = new JsonObject { ["name"] = name, ["arguments"] = arguments };
        return new("prompts/get", async (trace, cancellation) =>
            [await connection.Session.RequestAsync("prompts/get", parameters, name, trace, cancellation).ConfigureAwait(false)])
        {
            Input = McpArguments.Text(parameters)
        };
    }

    private protected override void Complete(NativeActivityContext context, McpConnection connection, McpCall call)
    {
        var messages = (call.Result.Items("messages") ?? throw McpSession.Invalid(call.Method))
            .Select(message => McpPromptMessage.Read(message) ?? throw McpSession.Invalid(call.Method)).ToArray();
        call.Record.Output = string.Join("\n", messages.Select(message => message.Text ?? message.Content));
        Text?.Set(context, string.Join("\n", messages.Select(message => message.Text).Where(text => text != null)));
        Messages?.Set(context, messages);
    }
}
