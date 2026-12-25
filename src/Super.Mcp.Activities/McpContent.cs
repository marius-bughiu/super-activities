using System.Text.Json;

namespace Super.Mcp.Activities;

/// <summary>Reads content blocks, which tools and prompts share.</summary>
internal static class McpContent
{
    /// <summary>
    /// The text blocks of a result, one per line. Text inside an embedded resource counts too. Images, audio and links
    /// have no text.
    /// </summary>
    internal static string Text(IEnumerable<JsonElement> blocks) => string.Join("\n", blocks.Select(TextOf).Where(text => text != null));

    internal static string? TextOf(JsonElement block) => block.Text("type") switch
    {
        "text" => block.Text("text"),
        "resource" when block.TryGetProperty("resource", out var resource) => resource.Text("text"),
        _ => null
    };
}
