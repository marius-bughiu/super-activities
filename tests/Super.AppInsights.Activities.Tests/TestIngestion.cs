using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core.Pipeline;

namespace Super.AppInsights.Activities.Tests;

/// <summary>Intercepts the real Azure Monitor exporter after its Azure.Core pipeline has run.</summary>
internal sealed class TestIngestion : HttpMessageHandler
{
    private readonly HttpClient _client;
    internal HttpClientTransport Transport { get; }
    internal ConcurrentQueue<Uri> Destinations { get; } = new();
    internal ConcurrentQueue<JsonElement> Events { get; } = new();
    internal ConcurrentQueue<string?> Authorization { get; } = new();
    internal HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

    internal TestIngestion()
    {
        _client = new HttpClient(this, disposeHandler: false);
        Transport = new HttpClientTransport(_client);
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken token)
        => SendAsync(request, token).GetAwaiter().GetResult();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Destinations.Enqueue(request.RequestUri!);
        Authorization.Enqueue(request.Headers.Authorization?.ToString());
        var body = await request.Content!.ReadAsStringAsync(token);
        foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            using var json = JsonDocument.Parse(line);
            Events.Enqueue(json.RootElement.Clone());
        }
        return new HttpResponseMessage(Status)
        {
            RequestMessage = request,
            Content = new StringContent(Status == HttpStatusCode.OK ? "{}" : "{\"error\":\"sensitive\"}", Encoding.UTF8, "application/json"),
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Transport.Dispose();
            _client.Dispose();
        }
        base.Dispose(disposing);
    }
}
