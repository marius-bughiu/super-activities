using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace Super.Extensions;

// A caller can pass a workflow resolver directly to a portable client. In that case
// use the run's approved binding, including its credential rules and invalidation.
internal interface IHttpProfileProvider
{
    HttpProfile Profile { get; }
}

/// <summary>Portable HTTP and TLS factory. Cache only resolved values, never a caller or resolver.</summary>
internal sealed class HttpProfile
{
    internal const string SettingsKey = "Super.Extensions.OutboundHttp";
    internal const string ProxyPasswordKey = "Super.Extensions.ProxyPassword";

    private static readonly Dictionary<(string? Profile, string? Credential), HttpProfile> Profiles = new();
    private static readonly byte[] CacheSalt = RandomNumberGenerator.GetBytes(32);
    private readonly HttpProfileSettings _settings;
    private readonly OutboundTls _tls;
    private readonly Lazy<SocketsHttpHandler> _delivery;
    private readonly Lazy<SocketsHttpHandler> _identity;
    private readonly Lazy<HttpProfile> _direct;
    private readonly IWebProxy? _explicitProxy;
    private const int MaxProfiles = 256;

    private HttpProfile(HttpProfileSettings settings, OutboundTls tls, string? partition)
    {
        _settings = settings;
        _tls = tls;
        StoragePartition = partition;
        if (settings.ProxyMode == "explicit") _explicitProxy = new ExplicitProxy(settings);
        _delivery = new(() => Handler(identity: false));
        _identity = new(() => Handler(identity: true));
        _direct = new(() => settings.ProxyMode == "none" ? this : new(settings.WithoutProxy(), tls, partition));
    }

    // The standalone CLI has no workflow asset provider. The workflow adapter
    // uses its own binding checks before handing resolved settings to Load.
#pragma warning disable SUPEREXP001
    internal static HttpProfile Resolve(IConfigurationResolver settings) =>
        settings is IHttpProfileProvider provider
            ? provider.Profile
            : Load(HttpProfileSettings.Read(settings, environmentPassword: true));
#pragma warning restore SUPEREXP001

    internal static HttpProfile Load(HttpProfileSettings settings, X509Certificate2? client = null)
    {
        var tls = new OutboundTls(settings, client);
        try
        {
            // The on-disk partition contains no password-derived data. A separately
            // keyed process-local identity prevents reuse after credential rotation.
            var partition = Partition(settings, tls);
            string? credential = null;
            if (settings.ProxyPassword is { } password)
            {
                var bytes = Encoding.UTF8.GetBytes(password);
                try { credential = Convert.ToHexString(HMACSHA256.HashData(CacheSalt, bytes)); }
                finally { CryptographicOperations.ZeroMemory(bytes); }
            }
            lock (Profiles)
            {
                var key = (partition, credential);
                if (Profiles.TryGetValue(key, out var existing)) return existing;
                if (Profiles.Count >= MaxProfiles)
                    throw new InvalidOperationException("Too many outbound profiles. Recycle the executor before adding more.");
                var result = new HttpProfile(settings, tls, partition);
                Profiles.Add(key, result);
                tls = null;
                return result;
            }
        }
        finally { tls?.Release(); }
    }

    /// <summary>Opaque partition for offline replay. Null preserves default storage locations.</summary>
    internal string? StoragePartition { get; }

    private static string? Partition(HttpProfileSettings settings, OutboundTls tls)
    {
        if (settings.ProxyMode == "system" && settings.CaBundle == null && tls.ClientId == null &&
            settings.Protocols == SslProtocols.None && settings.ConnectTimeout == TimeSpan.FromSeconds(10) &&
            settings.RequestTimeout == TimeSpan.FromSeconds(100)) return null;
        var profile = JsonSerializer.SerializeToUtf8Bytes(new
        {
            settings.ProxyMode, settings.ProxyUrl, settings.Bypass, settings.ProxyUsername,
            settings.Protocols, settings.ConnectTimeout, settings.RequestTimeout,
            settings.StoreLocation, tls.ClientId, tls.TrustIdentities
        });
        return Convert.ToHexString(SHA256.HashData(profile));
    }

    /// <summary>Create an HTTP client for delivery. Redirects and cookie storage are disabled.</summary>
    internal HttpClient CreateClient() => Create(_delivery.Value);

    /// <summary>This profile without its proxy.</summary>
    internal HttpProfile Direct => _direct.Value;

    internal bool UsesProxy(Uri endpoint) =>
        _settings.ProxyMode != "none" && !(_explicitProxy ?? HttpClient.DefaultProxy).IsBypassed(endpoint);

    /// <summary>
    /// Create a credential client without the collector's client certificate.
    /// Loopback and platform-managed identity requests bypass all proxies.
    /// </summary>
    internal HttpClient CreateIdentityClient() => Create(_identity.Value);

    // Never use the collector certificate for OAuth. A job that explicitly
    // opts into mTLS supplies its own identity and owns this connection pool.
    internal HttpClient CreateIdentityClient(X509Certificate2 certificate)
    {
        var handler = Handler(identity: true);
        handler.SslOptions.ClientCertificates = new X509CertificateCollection { certificate };
        return Create(handler, disposeHandler: true);
    }

    /// <summary>
    /// Prepare a separate TLS options object for a direct, non-HTTP connection to a host.
    /// Supply the expected DNS name or IP address, without a scheme, port or path.
    /// </summary>
    internal SslClientAuthenticationOptions CreateTlsOptions(string targetHost)
    {
        if (Uri.CheckHostName(targetHost) == UriHostNameType.Unknown)
            throw new ArgumentException("Supply the expected server host name.", nameof(targetHost));
        return _tls.Options(targetHost);
    }

    private HttpClient Create(SocketsHttpHandler handler, bool disposeHandler = false) =>
        new HttpClient(handler, disposeHandler) { Timeout = _settings.RequestTimeout };

    private SocketsHttpHandler Handler(bool identity)
    {
        bool useProxy = _settings.ProxyMode != "none";
        return new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            // An export must not cause telemetry of its own. Without a propagator the handler creates
            // no client span for another tracer in the process and sends no traceparent.
            ActivityHeadersPropagator = null,
            UseProxy = useProxy,
            Proxy = identity && useProxy ? new IdentityProxy(_explicitProxy ?? HttpClient.DefaultProxy) : _explicitProxy,
            ConnectTimeout = _settings.ConnectTimeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            SslOptions = _tls.Options(identity: identity)
        };
    }

    // WebProxy bypass entries are regular expressions and WebProxy bypasses
    // loopback addresses automatically. Explicit mode follows exactly the list.
    private sealed class ExplicitProxy(HttpProfileSettings settings) : IWebProxy
    {
        public ICredentials? Credentials { get; set; } = settings.ProxyUsername == null
            ? null : new NetworkCredential(settings.ProxyUsername, settings.ProxyPassword);
        public Uri? GetProxy(Uri destination) => IsBypassed(destination) ? null : settings.ProxyUrl;

        public bool IsBypassed(Uri host)
        {
            var name = host.IdnHost.TrimEnd('.');
            foreach (var pattern in settings.Bypass)
            {
                if (pattern.StartsWith("*.", StringComparison.Ordinal)
                    ? name.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase)
                    : name.Equals(pattern, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }

    private sealed class IdentityProxy(IWebProxy inner) : IWebProxy
    {
        public ICredentials? Credentials { get; set; } = inner.Credentials;
        public Uri? GetProxy(Uri destination) => IsMetadata(destination) ? null : inner.GetProxy(destination);
        public bool IsBypassed(Uri host) => IsMetadata(host) || inner.IsBypassed(host);
        private static bool IsMetadata(Uri host) => host.IsLoopback || host.IdnHost == "169.254.169.254" ||
            IsPlatformEndpoint(host, "IDENTITY_ENDPOINT") || IsPlatformEndpoint(host, "MSI_ENDPOINT");

        private static bool IsPlatformEndpoint(Uri host, string variable) =>
            Uri.TryCreate(Environment.GetEnvironmentVariable(variable), UriKind.Absolute, out var address) &&
            host.Scheme == address.Scheme && host.Port == address.Port &&
            host.IdnHost.Equals(address.IdnHost, StringComparison.OrdinalIgnoreCase);
    }
}
