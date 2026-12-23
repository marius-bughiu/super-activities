using System.Net;
using System.Net.Security;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using UiPath.Activities.Api.Base;

namespace Super.Extensions;

/// <summary>
/// Shared outbound transport for HTTP sinks. The factory owns the connection pools.
/// Dispose each returned client when its consumer is done. A profile holds no workflow
/// or settings reader. Rebinding resolves current trust and credential material again.
/// </summary>
public sealed partial class OutboundHttp
{
    private static readonly ConditionalWeakTable<RunConfiguration, OutboundHttp> Bindings = new();
    private static readonly Dictionary<(string? Profile, string? Credential), OutboundHttp> Profiles = new();
    private static readonly byte[] CacheSalt = RandomNumberGenerator.GetBytes(32);
    private readonly OutboundSettings _settings;
    private readonly OutboundTls _tls;
    private readonly Lazy<SocketsHttpHandler> _delivery;
    private readonly Lazy<SocketsHttpHandler> _identity;
    private readonly IWebProxy? _explicitProxy;
    private const int MaxProfiles = 256;

    private OutboundHttp(OutboundSettings settings, OutboundTls tls, string? partition)
    {
        _settings = settings;
        _tls = tls;
        StoragePartition = partition;
        if (settings.ProxyMode == "explicit") _explicitProxy = new ExplicitProxy(settings);
        _delivery = new(() => Handler(identity: false));
        _identity = new(() => Handler(identity: true));
    }

    /// <summary>
    /// Resolve a workflow binding or plain host settings. Invalid configuration stops
    /// creation without falling back to another proxy, client identity or trust store.
    /// </summary>
    public static OutboundHttp Resolve(IActivitiesSettingsReader? settings)
    {
        if (settings is not RunConfiguration run) return Load(OutboundSettings.Read(settings));
        // A late asset lookup can invalidate a previously successful binding.
        run.EnsureValid();
        return Bindings.GetValue(run, static r => Load(OutboundSettings.Read(r)));
    }

    internal static OutboundHttp CreateForTests(OutboundSettings settings, X509Certificate2? clientCertificate = null) =>
        Load(settings, clientCertificate);

    private static OutboundHttp Load(OutboundSettings settings, X509Certificate2? client = null)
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
                var result = new OutboundHttp(settings, tls, partition);
                Profiles.Add(key, result);
                tls = null;
                return result;
            }
        }
        finally { tls?.Release(); }
    }

    /// <summary>Opaque partition for offline replay. Null preserves default storage locations.</summary>
    public string? StoragePartition { get; }

    /// <summary>Whether the two bindings can share an exporter and its credentials.</summary>
    public bool SharesTransportWith(OutboundHttp other) => ReferenceEquals(this, other);

    private static string? Partition(OutboundSettings settings, OutboundTls tls)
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
    public HttpClient CreateClient() => Create(_delivery.Value);

    internal bool UsesProxy(Uri endpoint) =>
        _settings.ProxyMode != "none" && !(_explicitProxy ?? HttpClient.DefaultProxy).IsBypassed(endpoint);

    /// <summary>
    /// Create a credential client without the collector's client certificate.
    /// Loopback and platform-managed identity requests bypass all proxies.
    /// </summary>
    public HttpClient CreateIdentityClient() => Create(_identity.Value);

    /// <summary>
    /// Prepare a separate TLS options object for a direct, non-HTTP connection to a host.
    /// Supply the expected DNS name or IP address, without a scheme, port or path.
    /// </summary>
    public SslClientAuthenticationOptions CreateTlsOptions(string targetHost)
    {
        if (Uri.CheckHostName(targetHost) == UriHostNameType.Unknown)
            throw new ArgumentException("Supply the expected server host name.", nameof(targetHost));
        return _tls.Options(targetHost);
    }

    private HttpClient Create(SocketsHttpHandler handler) =>
        new HttpClient(handler, disposeHandler: false) { Timeout = _settings.RequestTimeout };

    private SocketsHttpHandler Handler(bool identity)
    {
        bool useProxy = _settings.ProxyMode != "none";
        return new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            UseProxy = useProxy,
            Proxy = identity && useProxy ? new IdentityProxy(_explicitProxy ?? HttpClient.DefaultProxy) : _explicitProxy,
            ConnectTimeout = _settings.ConnectTimeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            SslOptions = _tls.Options(identity: identity)
        };
    }

    // WebProxy bypass entries are regular expressions and WebProxy bypasses
    // loopback addresses automatically. Explicit mode follows exactly the list.
    private sealed class ExplicitProxy(OutboundSettings settings) : IWebProxy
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
