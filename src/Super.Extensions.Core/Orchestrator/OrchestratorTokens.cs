using Super.Extensions;

namespace Super.Orchestrator;

// Never use a record for credentials. Its generated ToString prints fields.
internal sealed class Bearer(string value, DateTimeOffset expires)
{
    internal string Value { get; } = !string.IsNullOrWhiteSpace(value) && value.All(c => c is > ' ' and <= '~')
        ? value : throw new OrchestratorException("The access token is missing or malformed.");
    internal DateTimeOffset RefreshAt { get; } = expires;
}

internal abstract class OrchestratorTokens
{
    internal const string SecretKey = "Super.Orchestrator.ClientSecret";
    internal const string PatKey = "Super.Orchestrator.PersonalAccessToken";

    internal virtual bool CanRefresh => true;
    internal abstract Task<Bearer> GetAsync(Bearer? rejected, CancellationToken cancellation);

    // Keep resolver and workflow references out of the token cache.
#pragma warning disable SUPEREXP001
    internal static OrchestratorTokens FromSettings(IConfigurationResolver settings, Uri endpoint, string? scope,
        OrchestratorTransport transport)
    {
        if (scope == null) return new Personal(Required(PatKey, "SUPER_ORCHESTRATOR_PAT", true));
        if (string.IsNullOrWhiteSpace(scope) || scope.Any(char.IsControl)) throw new ArgumentException();
        return new External(endpoint, transport, Required("Super.Orchestrator.ClientId", "SUPER_ORCHESTRATOR_CLIENT_ID", false),
            Required(SecretKey, "SUPER_ORCHESTRATOR_CLIENT_SECRET", true), scope);

        string Required(string key, string variable, bool secret)
        {
            var item = settings.Resolve(key, secret, variable);
            var value = item?.GetValue();
            if (string.IsNullOrWhiteSpace(value) || value.TrimStart().StartsWith("asset:", StringComparison.OrdinalIgnoreCase) ||
                secret && item!.Source is not (ConfigurationSource.Environment or ConfigurationSource.Workflow or ConfigurationSource.Asset))
                throw new ArgumentException();
            return value;
        }
    }
#pragma warning restore SUPEREXP001

    internal sealed class Robot(Func<bool, CancellationToken, Task<string>> getToken) : OrchestratorTokens
    {
        // IAccessProvider owns the cache and does not expose the expiry time.
        internal override async Task<Bearer> GetAsync(Bearer? rejected, CancellationToken cancellation)
        {
            var value = await getToken(rejected != null, cancellation).ConfigureAwait(false);
            return new Bearer(value, DateTimeOffset.MaxValue);
        }
    }

    private sealed class Personal(string value) : OrchestratorTokens
    {
        private readonly Bearer _token = new(value, DateTimeOffset.MaxValue);
        internal override bool CanRefresh => false;
        internal override Task<Bearer> GetAsync(Bearer? rejected, CancellationToken cancellation) => Task.FromResult(_token);
    }

    private sealed class External(Uri endpoint, OrchestratorTransport transport, string clientId, string secret, string scope)
        : OrchestratorTokens
    {
        private readonly SemaphoreSlim _refresh = new(1, 1);
        private Bearer? _current;

        internal override async Task<Bearer> GetAsync(Bearer? rejected, CancellationToken cancellation)
        {
            await _refresh.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                var now = transport.UtcNow();
                if (_current != null && !ReferenceEquals(_current, rejected) && _current.RefreshAt > now)
                    return _current;
                _current = null;
                // A rate-limited grant can be retried after a long delay. Only
                // the attempt that actually issued the token starts its clock.
                using var response = await transport.SendAsync(() =>
                {
                    now = transport.UtcNow();
                    return Request();
                }, true, cancellation).ConfigureAwait(false);
                var token = response.RootElement.GetProperty("access_token").GetString();
                int lifetime = response.RootElement.GetProperty("expires_in").GetInt32();
                if (lifetime <= 0 || token == null) throw OrchestratorException.InvalidResponse();
                var refreshAt = now.AddSeconds(lifetime - Math.Min(60, lifetime * .1));
                return _current = new Bearer(token, refreshAt);
            }
            finally { _refresh.Release(); }
        }

        private HttpRequestMessage Request() => new(HttpMethod.Post, endpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = clientId,
                ["client_secret"] = secret,
                ["scope"] = scope
            })
        };
    }
}
