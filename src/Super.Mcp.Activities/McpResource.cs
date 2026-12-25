using System.Text.Json;

namespace Super.Mcp.Activities;

/// <summary>A resource as its server describes it. Do not trust the texts.</summary>
public sealed class McpResource
{
    private McpResource(JsonElement resource, string uri) => (Uri, Name, Title, Description, MimeType, Size) =
        (uri, resource.Text("name"), resource.Text("title"), resource.Text("description"), resource.Text("mimeType"),
            resource.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out long bytes) ? bytes : null);

    /// <summary>Address for Read MCP Resource.</summary>
    public string Uri { get; }
    /// <summary>Name of the resource.</summary>
    public string? Name { get; }
    /// <summary>Name for people, if there is one.</summary>
    public string? Title { get; }
    /// <summary>What the server says about the resource.</summary>
    public string? Description { get; }
    /// <summary>Type of the content, such as text/plain.</summary>
    public string? MimeType { get; }
    /// <summary>Size in bytes, if the server tells it.</summary>
    public long? Size { get; }

    internal static McpResource? Read(JsonElement resource) => resource.Text("uri") is { Length: > 0 } uri ? new(resource, uri) : null;
}

/// <summary>One part of the content of a resource. It has a text or data.</summary>
public sealed class McpResourceContent
{
    private McpResourceContent(string uri, string? mimeType, string? text, byte[]? data) => (Uri, MimeType, Text, Data) = (uri, mimeType, text, data);

    /// <summary>Address of this part.</summary>
    public string Uri { get; }
    /// <summary>Type of the content, such as text/plain.</summary>
    public string? MimeType { get; }
    /// <summary>The content of a text resource.</summary>
    public string? Text { get; }
    /// <summary>The content of a binary resource. Check it before you save or open it.</summary>
    public byte[]? Data { get; }

    internal static McpResourceContent? Read(JsonElement part)
    {
        if (part.Text("uri") is not { } uri) return null;
        if (part.Text("text") is { } text) return new(uri, part.Text("mimeType"), text, null);
        return part.TryGetProperty("blob", out var blob) && blob.ValueKind == JsonValueKind.String && blob.TryGetBytesFromBase64(out var data)
            ? new(uri, part.Text("mimeType"), null, data) : null;
    }
}
