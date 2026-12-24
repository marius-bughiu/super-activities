using System.Net.Security;
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;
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
    private static readonly ConditionalWeakTable<HttpProfile, OutboundHttp> Facades = new();

    private OutboundHttp(HttpProfile profile) => Profile = profile;
    internal HttpProfile Profile { get; }

    /// <summary>
    /// Resolve a workflow binding or plain host settings. Invalid configuration stops
    /// creation without falling back to another proxy, client identity or trust store.
    /// </summary>
    public static OutboundHttp Resolve(IActivitiesSettingsReader? settings)
    {
        if (settings is not RunConfiguration run) return FromSettings(OutboundSettings.Read(settings));
        // A late asset lookup can invalidate a previously successful binding. A missing capture level stops
        // telemetry only. Load Configuration connects to read it.
        if (!run.AwaitsLevel) run.EnsureValid();
        return Bindings.GetValue(run, static r => FromSettings(OutboundSettings.Read(r)));
    }

    /// <summary>
    /// As <see cref="Resolve"/>, for one of several destinations of a sink. Settings that cannot be read, such as a missing
    /// asset, end only this call. The configuration of the run stays valid for the others.
    /// </summary>
    internal static OutboundHttp ResolveOptional(RunConfiguration run)
    {
        if (!run.AwaitsLevel) run.EnsureValid();
        return Bindings.GetValue(run, static r => FromSettings(OutboundSettings.Read(r, optional: true)));
    }

    internal static OutboundHttp FromSettings(HttpProfileSettings settings, X509Certificate2? clientCertificate = null) =>
        Facades.GetValue(HttpProfile.Load(settings, clientCertificate), static profile => new OutboundHttp(profile));

    /// <summary>Opaque partition for offline replay. Null preserves default storage locations.</summary>
    public string? StoragePartition => Profile.StoragePartition;

    /// <summary>Whether the two bindings can share an exporter and its credentials.</summary>
    public bool SharesTransportWith(OutboundHttp other) => ReferenceEquals(this, other);

    /// <summary>Create an HTTP client for delivery. Redirects and cookie storage are disabled.</summary>
    public HttpClient CreateClient() => Profile.CreateClient();

    internal bool UsesProxy(Uri endpoint) => Profile.UsesProxy(endpoint);

    /// <summary>
    /// The transport for one destination of a sink that may use plain HTTP on this computer. A loopback
    /// request skips the proxy in every mode. Through a proxy it could leave the computer and would
    /// arrive at the proxy's own loopback address.
    /// </summary>
    internal OutboundHttp For(Uri endpoint) => endpoint.IsLoopback
        ? Facades.GetValue(Profile.Direct, static profile => new OutboundHttp(profile)) : this;

    /// <summary>
    /// Create a credential client without the collector's client certificate.
    /// Loopback and platform-managed identity requests bypass all proxies.
    /// </summary>
    public HttpClient CreateIdentityClient() => Profile.CreateIdentityClient();

    /// <summary>
    /// Prepare a separate TLS options object for a direct, non-HTTP connection to a host.
    /// Supply the expected DNS name or IP address, without a scheme, port or path.
    /// </summary>
    public SslClientAuthenticationOptions CreateTlsOptions(string targetHost) => Profile.CreateTlsOptions(targetHost);
}
