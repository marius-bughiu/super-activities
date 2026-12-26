using System.Net;
using System.Text;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using Super.Shared;

namespace Super.Audit.Activities.Tests;

/// <summary>Answers in order and keeps what each request really held.</summary>
internal sealed class StubService(params (int Status, string Body)[] replies) : HttpMessageHandler
{
    internal List<(string Line, Dictionary<string, string> Headers, byte[] Body)> Requests { get; } = [];
    internal Func<HttpRequestMessage, CancellationToken, Task>? Before { get; init; }
    internal HttpClient Client => new(this, disposeHandler: false);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Before != null) await Before(request, cancellationToken);
        byte[] body = request.Content == null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var headers = request.Headers.NonValidated.Concat(request.Content?.Headers.NonValidated.ToArray() ?? [])
            .ToDictionary(header => header.Key, header => string.Join(",", header.Value), StringComparer.OrdinalIgnoreCase);
        int index;
        lock (Requests)
        {
            index = Requests.Count;
            Requests.Add(($"{request.Method} {request.RequestUri!.AbsoluteUri}", headers, body));
        }
        var (status, text) = replies[Math.Min(index, replies.Length - 1)];
        return new((HttpStatusCode)status) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text)) };
    }

    internal string Text(int request) => Encoding.UTF8.GetString(Requests[request].Body);
}

internal static class CloudTestData
{
    internal static readonly HttpProfile Profile = OutboundHttp.Resolve(new RunConfiguration(environment: _ => null, machine: () => new Dictionary<string, string>())).Profile;
    internal static readonly DateTime Now = new(2026, 3, 19, 10, 15, 30, DateTimeKind.Utc);

    /// <summary>The published example keys of AWS. They belong to no account.</summary>
    internal static readonly AwsKeys Example = new("AKIDEXAMPLE", "wJalrXUtnFEMI/K7MDENG+bPxRfiCYEXAMPLEKEY", null);

    internal static AwsCredential Aws => new(Example) { UtcNow = () => Now };

    /// <summary>The transport of a run that knows the certificate authority of a test server.</summary>
    internal static HttpProfile Trusting(OutboundTestServer server) => OutboundHttp.Resolve(new RunConfiguration(
        environment: name => name == RunConfiguration.Variable(SuperExtensionsSettingKeys.OutboundHttp)
            ? JsonSerializer.Serialize(new { proxyMode = "none", caBundle = server.Bundle }) : null,
        machine: () => new Dictionary<string, string>())).Profile;

    /// <summary>A managed identity whose tokens are always the same synthetic text.</summary>
    internal static AzureCredential Azure(StubService? identity = null) =>
        new(Profile, (identity ?? new StubService((200, """{"access_token":"synthetic-token","expires_in":"3600"}"""))).Client);
}
