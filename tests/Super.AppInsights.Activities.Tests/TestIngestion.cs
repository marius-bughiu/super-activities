using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core.Pipeline;

namespace Super.AppInsights.Activities.Tests;

/// <summary>Intercepts the real Azure Monitor exporter after its Azure.Core pipeline has run.</summary>
internal sealed class TestIngestion : IDisposable
{
    internal HttpClientTransport Transport { get; }
    internal ConcurrentQueue<Uri> Destinations { get; } = new();
    internal ConcurrentQueue<JsonElement> Events { get; } = new();
    internal ConcurrentQueue<string?> Authorization { get; } = new();
    internal HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
    internal TimeSpan Delay { get; init; }

    /// <summary>The envelopes of one type, such as RequestData.</summary>
    internal JsonElement[] All(string kind) => Events
        .Where(item => item.GetProperty("data").GetProperty("baseType").GetString() == kind).ToArray();

    internal JsonElement Single(string kind) => Xunit.Assert.Single(All(kind));

    /// <summary>Answer the first request with a redirect to this address.</summary>
    internal string? Redirect { get; set; }

    internal TestIngestion() => Transport = new HttpClientTransport(new Receiver(this));

    private sealed class Receiver(TestIngestion owner) : HttpMessageHandler
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken token)
            => owner.ReceiveAsync(request, token).GetAwaiter().GetResult();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => owner.ReceiveAsync(request, token);
    }

    private async Task<HttpResponseMessage> ReceiveAsync(HttpRequestMessage request, CancellationToken token)
    {
        Destinations.Enqueue(request.RequestUri!);
        Authorization.Enqueue(request.Headers.Authorization?.ToString());
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, token);
        var body = await request.Content!.ReadAsStringAsync(token);
        foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            using var json = JsonDocument.Parse(line);
            Events.Enqueue(json.RootElement.Clone());
        }
        if (Redirect is { } target)
        {
            Redirect = null;
            return new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
            {
                RequestMessage = request,
                Headers = { Location = new Uri(target) },
            };
        }
        return new HttpResponseMessage(Status)
        {
            RequestMessage = request,
            Content = new StringContent(Status == HttpStatusCode.OK ? "{}" : "{\"error\":\"sensitive\"}", Encoding.UTF8, "application/json"),
        };
    }

    public void Dispose() => Transport.Dispose();
}
