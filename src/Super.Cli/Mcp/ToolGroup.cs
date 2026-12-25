using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Super.Cli.Trace;
using Super.Extensions;

namespace Super.Cli.Mcp;

/// <summary>Tools that are turned on together with --tools. To add a group, add it to All. Create takes the options of the group and makes its tools with Tool.</summary>
internal sealed record ToolGroup(string Name, string About, string Options, Func<CommandOptions, IEnumerable<McpServerTool>> Create)
{
    internal static IReadOnlyList<ToolGroup> All { get; } =
    [
        new("trace", "Traces and failure snapshots of jobs", TraceSettings.Options, options => TraceTools.Create(new TraceSettings(options, Environment.GetEnvironmentVariable)))
    ];

    /// <summary>Every tool is made here, so every tool is marked as one that only reads.</summary>
    internal static McpServerTool Tool(string name, string title, string description, Delegate method) => McpServerTool.Create(method, new()
    {
        Name = name, Title = title, Description = description,
        ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true
    });

    /// <summary>The protocol asks for the structured result as text too, because some clients read only one of them.</summary>
    internal static async Task<CallToolResult> ResultAsync(Func<Task<byte[]>> read)
    {
        try
        {
            byte[] json = await read();
            using var document = JsonDocument.Parse(json);
            return new()
            {
                Content = [new TextContentBlock { Text = System.Text.Encoding.UTF8.GetString(json) }],
                StructuredContent = document.RootElement.Clone()
            };
        }
        catch (Exception error) when (error is not OperationCanceledException && !ExceptionGuard.IsFatal(error))
        {
            return new() { IsError = true, Content = [new TextContentBlock { Text = TraceSettings.Explain(error) }] };
        }
    }
}
