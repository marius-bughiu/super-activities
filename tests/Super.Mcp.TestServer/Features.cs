using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Super.Mcp.TestServer;

[McpServerToolType]
public sealed class Tools
{
    [McpServerTool(Name = "echo"), Description("Returns the message.")]
    public static string Echo(string message) => "Echo: " + message;

    [McpServerTool(Name = "add", UseStructuredContent = true), Description("Adds two numbers.")]
    public static Sum Add(int a, int b) => new(a + b);

    [McpServerTool(Name = "describe"), Description("Returns the arguments as they arrived.")]
    public static string Describe(System.Text.Json.JsonElement value) => value.GetRawText();

    [McpServerTool(Name = "fail"), Description("Reports an error of its own.")]
    public static CallToolResult Fail(string reason) => new() { IsError = true, Content = [new TextContentBlock { Text = reason }] };

    [McpServerTool(Name = "picture"), Description("Returns a text, an image and a resource.")]
    public static IEnumerable<ContentBlock> Picture() =>
    [
        new TextContentBlock { Text = "One pixel" }, ImageContentBlock.FromBytes(new byte[] { 1, 2, 3 }, "image/png"),
        new EmbeddedResourceBlock { Resource = new TextResourceContents { Uri = "test://note", Text = "A note" } }
    ];

    [McpServerTool(Name = "wait"), Description("Answers late.")]
    public static async Task<string> Wait(int milliseconds, IProgress<ProgressNotificationValue> progress, CancellationToken cancellation)
    {
        progress.Report(new() { Progress = 0 });
        await Task.Delay(milliseconds, cancellation);
        return "Done";
    }

    [McpServerTool(Name = "region"), Description("Wants an argument in a header.")]
    public static string Region([McpHeader("Region")] string region) => "Region: " + region;

    [McpServerTool(Name = "large"), Description("Returns a long text.")]
    public static string Large(int length) => new('x', length);

    [McpServerTool(Name = "environment"), Description("Names the variables of the server.")]
    public static string[] Variables() => [.. Environment.GetEnvironmentVariables().Keys.Cast<string>().Order()];

    [McpServerTool(Name = "variable"), Description("Returns one variable of the server.")]
    public static string Variable(string name) => Environment.GetEnvironmentVariable(name) ?? "";

    [McpServerTool(Name = "stop"), Description("Ends the server without an answer.")]
    public static string Stop()
    {
        Environment.Exit(7);
        return "";
    }
}

public sealed record Sum(int Total);

[McpServerPromptType]
public sealed class Prompts
{
    [McpServerPrompt(Name = "greet"), Description("Greets a person.")]
    public static string Greet(string name) => $"Say hello to {name}.";
}

[McpServerResourceType]
public sealed class Resources
{
    [McpServerResource(UriTemplate = "test://greeting", Name = "greeting", MimeType = "text/plain"), Description("A text.")]
    public static string Greeting() => "Hello";

    [McpServerResource(UriTemplate = "test://bytes", Name = "bytes", MimeType = "application/octet-stream"), Description("Some bytes.")]
    public static ResourceContents Bytes() => BlobResourceContents.FromBytes(new byte[] { 1, 2, 3 }, "test://bytes", "application/octet-stream");
}
