using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Super.Extensions;

namespace Super.Orchestrator;

/// <summary>
/// Read jobs and Robot assets using one deployment and credential binding. Dispose after use.
/// The instance can serve concurrent requests. Finish outstanding requests before disposing.
/// </summary>
public sealed partial class OrchestratorClient : IDisposable
{
    private readonly OrchestratorTransport _transport;
    private readonly OrchestratorTokens _tokens;
    // Null for the Robot, whose resource address names only the tenant.
    internal OrchestratorDeployment? Deployment { get; init; }
    private bool _disposed;

    internal OrchestratorClient(OrchestratorTransport transport, OrchestratorTokens tokens)
    {
        _transport = transport;
        _tokens = tokens;
    }

#pragma warning disable SUPEREXP001
    /// <summary>
    /// Resolve an application ID and secret, exchanging them for a token scoped to this instance.
    /// Set maxRetries to 0–5 to limit retries per HTTP request after rate limiting.
    /// </summary>
    public static OrchestratorClient WithExternalApplication(OrchestratorDeployment deployment,
        IConfigurationResolver settings, string scope, int maxRetries = 3) =>
        Bind(deployment, settings, scope ?? throw new ArgumentNullException(nameof(scope)), null, maxRetries);

    internal static OrchestratorClient WithExternalApplication(OrchestratorDeployment deployment,
        IConfigurationResolver settings, string scope, HttpProfile profile) =>
        Bind(deployment, settings, scope ?? throw new ArgumentNullException(nameof(scope)), profile, 3);

    /// <summary>
    /// Resolve a personal access token. Create a new client after rotation.
    /// Set maxRetries to 0–5 to limit retries per HTTP request after rate limiting.
    /// </summary>
    public static OrchestratorClient WithPersonalAccessToken(OrchestratorDeployment deployment,
        IConfigurationResolver settings, int maxRetries = 3) =>
        Bind(deployment, settings, null, null, maxRetries);

    private static OrchestratorClient Bind(OrchestratorDeployment deployment, IConfigurationResolver settings,
        string? scope, HttpProfile? profile, int maxRetries)
    {
        if (maxRetries is < 0 or > 5) throw new ArgumentOutOfRangeException(nameof(maxRetries));
        OrchestratorTransport? transport = null;
        try
        {
            profile ??= HttpProfile.Resolve(settings);
            transport = new(deployment.BaseUrl, profile.CreateClient(), profile.CreateIdentityClient(), maxRetries);
            return new(transport, OrchestratorTokens.FromSettings(settings, deployment.TokenEndpoint, scope, transport)) { Deployment = deployment };
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            transport?.Dispose();
            throw new OrchestratorException("Check the deployment, outbound HTTP settings and Orchestrator credentials.");
        }
    }
#pragma warning restore SUPEREXP001

    internal static OrchestratorClient FromRobot(Uri resource, Func<bool, CancellationToken, Task<string>> token,
        HttpProfile profile) => new(new(OrchestratorDeployment.Resource(resource), profile.CreateClient(), profile.CreateIdentityClient(), 3),
            new OrchestratorTokens.Robot(token));

    private Task<JsonDocument> ReadAsync(string path, OrchestratorFolder? folder, CancellationToken cancellation) =>
        SendAsync(HttpMethod.Get, new Uri(_transport.Resource, "odata/" + path), folder, null, cancellation);

    /// <summary>
    /// Send one request. It is repeated only after HTTP 429 and once after 401, because Orchestrator then says that it did
    /// nothing. After a timeout, a lost connection or a server error nobody knows whether a change took effect, so the
    /// caller has to read the current state before it tries again.
    /// </summary>
    private async Task<JsonDocument> SendAsync(HttpMethod method, Uri uri, OrchestratorFolder? folder, byte[]? body, CancellationToken cancellation)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(OrchestratorClient));
        try
        {
            cancellation.ThrowIfCancellationRequested();
            Bearer? rejected = null;
            var budget = new OrchestratorTransport.RetryBudget();
            while (true)
            {
                var token = await _tokens.GetAsync(rejected, cancellation).ConfigureAwait(false);
                try
                {
                    return await _transport.SendAsync(Request, false, cancellation, budget).ConfigureAwait(false);
                }
                catch (OrchestratorException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized &&
                    rejected == null && _tokens.CanRefresh)
                {
                    rejected = token;
                }

                HttpRequestMessage Request()
                {
                    var request = new HttpRequestMessage(method, uri);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Value);
                    // The folder list and the audit belong to the tenant.
                    if (folder != null) request.Headers.Add(folder.Header, folder.Value);
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    if (body == null) return request;
                    request.Content = new ByteArrayContent(body);
                    request.Content.Headers.ContentType = new("application/json");
                    return request;
                }
            }
        }
        catch (OrchestratorException) { throw; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Provider, parser, cancellation and HTTP errors can echo the request.
            cancellation.ThrowIfCancellationRequested();
            throw new OrchestratorException(method == HttpMethod.Get
                ? "Cannot read from Orchestrator. Check access, network and response format."
                : "Orchestrator did not confirm a change. It can have taken effect. Check access and network.");
        }
    }

    /// <summary>Release this binding's HTTP clients. The shared transport pools remain available.</summary>
    public void Dispose()
    {
        _disposed = true;
        _transport.Dispose();
    }
}
