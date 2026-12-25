using System.Activities;
using System.ComponentModel;
using System.Text.Json;
using Super.Extensions;

namespace Super.Mcp.Activities;

/// <summary>
/// Calls one tool that the project allows. A tool that reports an error does not end the activity. Check
/// <see cref="IsError"/>.
/// </summary>
[DisplayName(Name)]
[Description("Calls a tool of an MCP server that the project allows.")]
public sealed class CallMcpTool : McpActivity
{
    private const string Name = "Call MCP Tool";
    internal const string ToolDescription = "Name of the tool. It is case-sensitive, and the allow-list of the project must contain it.";
    internal const string ArgumentsJsonDescription = "Arguments as one JSON object. Use this or Arguments.";
    internal const string ArgumentsDescription = "Arguments as a dictionary of texts, numbers, Booleans, dates, lists and dictionaries. Use this or Arguments (JSON).";
    internal const string TextDescription = "All text of the result, one block per line. It comes from the server, so do not trust it.";
    internal const string StructuredContentDescription = "Structured result as JSON, if the tool returns one.";
    internal const string ContentDescription = "All content blocks as a JSON array, including images and links.";
    internal const string IsErrorDescription = "True if the tool reports that it failed. The text then says why.";

    /// <summary>Creates a Call MCP Tool activity.</summary>
    public CallMcpTool() => DisplayName = Name;

    /// <summary>Name of the tool. It is case-sensitive.</summary>
    [RequiredArgument]
    [Description(ToolDescription)]
    public InArgument<string> Tool { get; set; } = new();

    /// <summary>Arguments as one JSON object.</summary>
    [Description(ArgumentsJsonDescription)]
    public InArgument<string>? ArgumentsJson { get; set; } = new();

    /// <summary>Arguments as a dictionary.</summary>
    [Description(ArgumentsDescription)]
    public InArgument<Dictionary<string, object>>? Arguments { get; set; } = new();

    /// <summary>All text of the result, one block per line.</summary>
    [Description(TextDescription)]
    public OutArgument<string>? Text { get; set; }

    /// <summary>Structured result as JSON. Null if the tool returns none.</summary>
    [Description(StructuredContentDescription)]
    public OutArgument<string>? StructuredContent { get; set; }

    /// <summary>All content blocks as a JSON array.</summary>
    [Description(ContentDescription)]
    public OutArgument<string>? Content { get; set; }

    /// <summary>Whether the tool reports that it failed.</summary>
    [Description(IsErrorDescription)]
    public OutArgument<bool>? IsError { get; set; }

    private protected override McpCall Prepare(NativeActivityContext context, McpConnection connection)
    {
        var tool = Tool.Get(context);
        if (string.IsNullOrWhiteSpace(tool)) throw new McpException($"'{DisplayName}' needs the name of a tool.");
        var json = ArgumentsJson?.Get(context);
        var arguments = McpArguments.Read(DisplayName, json, Arguments?.Get(context));
        return new("tools/call", async (trace, cancellation) => [await connection.Session.CallToolAsync(tool, arguments, trace, cancellation).ConfigureAwait(false)])
        {
            Tool = tool, Input = string.IsNullOrWhiteSpace(json) ? McpArguments.Text(arguments) : json
        };
    }

    private protected override void Complete(NativeActivityContext context, McpConnection connection, McpCall call)
    {
        var result = call.Result;
        var content = result.Items("content") ?? throw McpSession.Invalid(call.Method);
        bool failed = result.TryGetProperty("isError", out var flag) && flag.ValueKind switch
        {
            JsonValueKind.True => true,
            // Some servers write null for a field that they leave out.
            JsonValueKind.False or JsonValueKind.Null => false,
            // The tool may have failed. Do not call this a success.
            _ => throw McpSession.Invalid(call.Method)
        };
        string? blocks = result.Json("content") ?? "[]", structured = result.Json("structuredContent");
        // The outputs of this activity, so that somebody who kept them can check the hash.
        call.Record.Output = structured == null ? blocks : $"{blocks}\n{structured}";
        if (failed) (call.Record.Outcome, call.Record.ErrorType) = (AiCallOutcome.Failed, "tool_error");
        Text?.Set(context, McpContent.Text(content));
        StructuredContent?.Set(context, structured!);
        Content?.Set(context, blocks);
        IsError?.Set(context, failed);
    }
}
