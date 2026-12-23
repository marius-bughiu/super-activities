using Azure.Core;
using Azure.Core.Pipeline;

namespace Super.AppInsights.Activities;

internal sealed class AzureProfileTransport(HttpClient client) : HttpClientTransport(client)
{
    private readonly TimeSpan _timeout = client.Timeout;

    internal static void Apply(ClientOptions options, HttpPipelineTransport? transport)
    {
        if (transport == null) return;
        options.Transport = transport;
        // HttpClientTransport returns after the headers. Azure.Core uses a separate
        // network timeout for each subsequent read of the response body.
        if (transport is AzureProfileTransport profile) options.Retry.NetworkTimeout = profile._timeout;
    }
}
