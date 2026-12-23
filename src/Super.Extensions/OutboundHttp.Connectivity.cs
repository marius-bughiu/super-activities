using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Security.Authentication;
using UiPath.Activities.Api.Base;

namespace Super.Extensions;

/// <summary>Last stage reached by an on-demand HTTP destination check.</summary>
public enum ConnectivityStage
{
    /// <summary>The destination name could not be resolved locally.</summary>
    Dns,
    /// <summary>The selected proxy could not be reached or rejected the request.</summary>
    Proxy,
    /// <summary>The secure connection was not established.</summary>
    Tls,
    /// <summary>The HTTP request completed or the connection to the HTTP server failed.</summary>
    Http,
}

/// <summary>Detached result of an explicit HEAD request. Never includes the URL or response body.</summary>
/// <param name="Stage">Last network stage reached.</param>
/// <param name="StatusCode">HTTP status if available.</param>
/// <param name="Reachable">A destination replied, even if HEAD was rejected. This does not confirm delivery.</param>
/// <param name="CheckedAt">UTC when this check completed.</param>
[DataContract]
public sealed record ConnectivityResult(
    [property: DataMember] ConnectivityStage Stage,
    [property: DataMember] int? StatusCode,
    [property: DataMember] bool Reachable,
    [property: DataMember] DateTimeOffset CheckedAt);

public sealed partial class OutboundHttp
{
    // Only standalone registrations persist for the binding. Each synchronous
    // extension callback offers a route for one check, committed on success.
    internal sealed class Registration
    {
        internal (string Name, OutboundHttp Transport, Uri Endpoint)? Destination;
    }

    private sealed record Probe(OutboundHttp Transport, Uri Endpoint, SinkDiagnostics.CheckSlot Check);
    private static readonly ConditionalWeakTable<RunConfiguration, Dictionary<string, Probe>> Standalone = new();

    /// <summary>
    /// Register the actual delivery address for a later explicit check. Use the same public name
    /// as the pipeline. Outside a workflow binding this method performs no registration.
    /// </summary>
    public void RegisterSink(IActivitiesSettingsReader? settings, string name, Uri endpoint)
    {
        if (!SinkOptions.ValidName(name)) throw new ArgumentException("Supply a public sink name.", nameof(name));
        ValidateEndpoint(endpoint);
        if (settings is not RunConfiguration run || run.Disabled || run.Failed) return;
        if (RuntimeScope.Registration is { } registration)
        {
            if (ReferenceEquals(RuntimeScope.Settings, run)) registration.Destination = (name, this, endpoint);
            return;
        }
        var probes = Standalone.GetOrCreateValue(run);
        lock (probes)
        {
            if (probes.TryGetValue(name, out var current) && current.Transport == this && current.Endpoint == endpoint)
                return;
            var check = new SinkDiagnostics.CheckSlot();
            run.Health.Sinks.Register(name).Check = check;
            probes[name] = new Probe(this, endpoint, check);
        }
    }

    private static void ValidateEndpoint(Uri endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme is not ("http" or "https") ||
            endpoint.UserInfo.Length != 0 || endpoint.Fragment.Length != 0)
            throw new ArgumentException("Supply an absolute HTTP or HTTPS address without user information or a fragment.", nameof(endpoint));
    }

    internal static Task CheckRegisteredAsync(RunConfiguration run, CancellationToken cancellationToken = default,
        ExtensionDispatchTrackingParticipant? dispatcher = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (run.Disabled || run.Failed) return Task.CompletedTask;
        var snapshot = new Dictionary<string, Probe>();
        dispatcher?.RegisterConnectivity(run, (name, transport, endpoint) =>
            snapshot[name] = new(transport, endpoint, new()));
        if (run.Failed) return Task.CompletedTask;

        var probes = Standalone.GetOrCreateValue(run);
        lock (probes)
        {
            foreach (var pair in probes) snapshot.TryAdd(pair.Key, pair.Value);
            run.Health.Sinks.ResetChecks();
            foreach (var pair in snapshot) run.Health.Sinks.Register(pair.Key).Check = pair.Value.Check;
        }
        return Parallel.ForEachAsync(snapshot.Values,
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = 4 },
            async (probe, token) =>
            {
                var result = await probe.Transport.CheckAsync(probe.Endpoint, token).ConfigureAwait(false);
                if (!run.Failed) probe.Check.Result = result;
            });
    }

    /// <summary>
    /// Send an unauthenticated HEAD using the delivery profile, without creating an exporter
    /// or following redirects. A proxy may perform its own destination name resolution.
    /// </summary>
    public async Task<ConnectivityResult> CheckAsync(Uri endpoint, CancellationToken cancellationToken = default)
    {
        ValidateEndpoint(endpoint);
        cancellationToken.ThrowIfCancellationRequested();
        bool proxy = false;
        try
        {
            proxy = UsesProxy(endpoint);
            using var client = CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Head, endpoint);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            bool rejected = response.StatusCode == HttpStatusCode.ProxyAuthenticationRequired;
            return new(rejected ? ConnectivityStage.Proxy : ConnectivityStage.Http, (int)response.StatusCode,
                !rejected, DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            int? status = ex is HttpRequestException { StatusCode: { } code } ? (int)code : null;
            return new(FailureStage(ex, proxy, endpoint.Scheme == "https"), status, false, DateTimeOffset.UtcNow);
        }
    }

    // .NET 6 has no HttpRequestError. Never parse localized exception text
    // or emit the exception, which can include proxy and endpoint details.
    internal static ConnectivityStage FailureStage(Exception error, bool proxy, bool secure)
    {
        for (Exception? current = error; current != null; current = current.InnerException)
        {
            if (current is AuthenticationException) return ConnectivityStage.Tls;
            if (current is SocketException socket)
            {
                if (proxy) return ConnectivityStage.Proxy;
                if (socket.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData or
                    SocketError.TryAgain or SocketError.NoRecovery) return ConnectivityStage.Dns;
                if (socket.SocketErrorCode == SocketError.ConnectionRefused) return ConnectivityStage.Http;
            }
        }
        if (proxy) return ConnectivityStage.Proxy;
        // A server requiring mTLS can reset a TLS 1.3 connection just after
        // the client's handshake completes, without sending HTTP headers.
        return secure && error is HttpRequestException { InnerException: IOException }
            ? ConnectivityStage.Tls : ConnectivityStage.Http;
    }
}
