using System.Collections.Concurrent;
using System.Net;
using Super.Extensions;
using Super.Orchestrator;

namespace Super.Extensions.Core.Tests;

#pragma warning disable SUPEREXP001
internal sealed class OrchestratorFixture : HttpMessageHandler, IConfigurationResolver
{
    internal const string Personal = "pat-synthetic-8845";
    internal const string Secret = "secret+symbols&synthetic";
    internal const string Access = "token-synthetic-32545";
    internal const string Empty = """{"@odata.count":0,"value":[]}""";
    internal static readonly OrchestratorFolder Folder = OrchestratorFolder.ById(71);
    internal static readonly OrchestratorDeployment Deployment = OrchestratorDeployment.Cloud("acme", "ops");
    internal readonly ConcurrentQueue<Request> Sent = new();
    internal readonly Queue<HttpResponseMessage> Responses = new();
    internal readonly List<TimeSpan> Waits = [];
    internal DateTimeOffset Now { get; set; } = DateTimeOffset.Parse("2025-12-01T04:30:15Z");
    internal Func<Request, CancellationToken, Task<HttpResponseMessage>>? Reply { get; set; }
    internal Func<TimeSpan, CancellationToken, Task>? Wait { get; set; }
    internal Func<string, bool, string?>? ResolveValue { get; set; }

    internal sealed record Request(Uri Uri, string Method, string? Bearer, string[] Folders, string? Content);

    public ConfigurationValue? Resolve(string key, bool secret = false, string? environmentVariable = null)
    {
        if (ResolveValue != null) return ResolveValue(key, secret) is { } v ? new(v, ConfigurationSource.Environment) : null;
        return (key, secret) switch
        {
            ("Super.Orchestrator.ClientId", false) => new("app", ConfigurationSource.Environment),
            (OrchestratorTokens.SecretKey, true) => new(Secret, ConfigurationSource.Asset),
            (OrchestratorTokens.PatKey, true) => new(Personal, ConfigurationSource.Environment),
            _ => null
        };
    }

    internal OrchestratorClient Bind(string? scope = null, int retries = 3, OrchestratorDeployment? tenant = null)
    {
        tenant ??= Deployment;
        var transport = new OrchestratorTransport(tenant.BaseUrl, new HttpClient(this, false), new HttpClient(this, false),
            retries)
        {
            UtcNow = () => Now,
            Delay = Wait ?? ((duration, _) => { Waits.Add(duration); Now += duration; return Task.CompletedTask; })
        };
        return new(transport, OrchestratorTokens.FromSettings(this, tenant.TokenEndpoint, scope, transport)) { Deployment = tenant };
    }

    internal static HttpResponseMessage Json(string body, int status = 200) =>
        new((HttpStatusCode)status) { Content = new StringContent(body) };

    internal void Enqueue(string body, int status = 200) => Responses.Enqueue(Json(body, status));

    internal void RateLimit(string? delay)
    {
        var response = Json(Secret, 429);
        if (delay != null) response.Headers.TryAddWithoutValidation("Retry-After", delay);
        Responses.Enqueue(response);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellation)
    {
        var request = new Request(message.RequestUri!, message.Method.Method, message.Headers.Authorization?.ToString(),
            message.Headers.Where(pair => pair.Key.StartsWith("X-UIPATH-", StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.Key + "=" + pair.Value.Single()).ToArray(),
            message.Content == null ? null : await message.Content.ReadAsStringAsync(cancellation));
        Sent.Enqueue(request);
        return Reply == null ? Responses.Dequeue() : await Reply(request, cancellation);
    }
}
#pragma warning restore SUPEREXP001
