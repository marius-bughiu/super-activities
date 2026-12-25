using System.Text.Json;

namespace Super.Mcp.Activities;

/// <summary>One message of a prompt. Do not trust the text, also not when you pass it to a model.</summary>
public sealed class McpPromptMessage
{
    private McpPromptMessage(string role, string? text, string content) => (Role, Text, Content) = (role, text, content);

    /// <summary>Who says it, <c>user</c> or <c>assistant</c>.</summary>
    public string Role { get; }
    /// <summary>The text. Null for an image, audio or a link.</summary>
    public string? Text { get; }
    /// <summary>The content block as JSON, as the server sent it.</summary>
    public string Content { get; }

    internal static McpPromptMessage? Read(JsonElement message) =>
        message.Text("role") is { } role && message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Object
            ? new(role, McpContent.TextOf(content), content.GetRawText()) : null;
}
