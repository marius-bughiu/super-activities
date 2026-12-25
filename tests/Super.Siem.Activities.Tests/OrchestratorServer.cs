using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Super.Extensions;
using Super.Extensions.Core.Tests;
using Super.Extensions.Tests;
using static UiPath.Robot.Activities.Api.ExecutorFeatureKeys;

namespace Super.Siem.Activities.Tests;

/// <summary>The model of Orchestrator behind HTTPS, and a job whose Robot and project settings lead to it.</summary>
internal sealed class OrchestratorServer : IAsyncDisposable
{
    internal const string Secret = "synthetic-client-secret";
    private readonly OutboundTestServer _server;
    internal OrchestratorModel Model { get; } = new();
    internal OrchestratorRobot Robot { get; } = OrchestratorRobot.Create(AccessProvider, AccessProviderV3);
    internal RobotJob Job { get; }
    /// <summary>The bearer token of each request, with the folder headers.</summary>
    internal List<string> Headers { get; } = [];
    internal string? RetryAfter { get; set; }

    internal OrchestratorServer()
    {
        _server = new() { Reply = ReplyAsync };
        Job = new(Robot);
        Job.ProjectSettings[SuperExtensionsSettingKeys.OutboundHttp] =
            JsonSerializer.Serialize(new { caBundle = _server.Bundle, proxyMode = "none", requestTimeoutMs = 10000 });
        Job.ProjectSettings["Super.Orchestrator.ClientId"] = "407d0ecd-775d-4c52-9826-e9d7cdb5c548";
        Job.ProjectSettings["Super.Orchestrator.ClientSecret"] = "asset:Application";
        Job.Assets["Application"] = Secret;
        Robot.Provider.Resource = () => Task.FromResult(Address("cloud"));
    }

    internal string Address(string deployment) =>
        _server.Endpoint.GetLeftPart(UriPartial.Authority) + (deployment == "cloud" ? "/acme/ops/orchestrator_" : "/");

    internal static JsonArray Published(string name, string items) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Contracts", name + ".json")))![items]!.AsArray();

    private async Task ReplyAsync(Stream stream, string[] headers, CancellationToken token)
    {
        string? Header(string name) => headers.FirstOrDefault(line => line.StartsWith(name + ": ", StringComparison.OrdinalIgnoreCase))?[(name.Length + 2)..];
        var body = new byte[int.Parse(Header("Content-Length") ?? "0", CultureInfo.InvariantCulture)];
        await stream.ReadExactlyAsync(body, token);
        var request = headers[0].Split(' ');
        Headers.Add($"{Header("Authorization")} {Header("X-UIPATH-OrganizationUnitId") ?? Header("X-UIPATH-FolderPath")}");
        var (status, json) = Model.Answer(request[0], request[1], Encoding.UTF8.GetString(body));
        var content = Encoding.UTF8.GetBytes(json);
        string retry = status == 429 ? $"Retry-After: {RetryAfter}\r\n" : "";
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Reply\r\nDate: {Model.Now:R}\r\n{retry}Content-Type: application/json\r\n" +
            $"Content-Length: {content.Length}\r\nConnection: close\r\n\r\n"), token);
        await stream.WriteAsync(content, token);
    }

    public async ValueTask DisposeAsync()
    {
        Job.Dispose();
        await _server.DisposeAsync();
    }
}
