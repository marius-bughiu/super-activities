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
            transport = new(deployment.BaseUrl, profile.CreateClient(), scope == null ? null : profile.CreateIdentityClient(),
                maxRetries);
            return new(transport, OrchestratorTokens.FromSettings(settings, deployment.TokenEndpoint, scope, transport));
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            transport?.Dispose();
            throw new OrchestratorException("Check the deployment, outbound HTTP settings and Orchestrator credentials.");
        }
    }
#pragma warning restore SUPEREXP001

    internal static OrchestratorClient FromRobot(Uri resource, Func<bool, CancellationToken, Task<string>> token,
        HttpProfile profile) => new(new(OrchestratorDeployment.Resource(resource), profile.CreateClient(), null, 3),
            new OrchestratorTokens.Robot(token));

    private async Task<JsonDocument> ReadAsync(string path, OrchestratorFolder? folder, CancellationToken cancellation)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(OrchestratorClient));
        try
        {
            var uri = new Uri(_transport.Resource, "odata/" + path);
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
                    var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Value);
                    // The folder list belongs to the tenant.
                    if (folder != null) request.Headers.Add(folder.Header, folder.Value);
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    return request;
                }
            }
        }
        catch (OrchestratorException) { throw; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Provider, parser, cancellation and HTTP errors can echo the request.
            cancellation.ThrowIfCancellationRequested();
            throw new OrchestratorException("Cannot read from Orchestrator. Check access, network and response format.");
        }
    }

    /// <summary>Release this binding's HTTP clients. The shared transport pools remain available.</summary>
    public void Dispose()
    {
        _disposed = true;
        _transport.Dispose();
    }
}
