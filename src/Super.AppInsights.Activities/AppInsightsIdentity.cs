using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Identity;
using Super.Extensions;
using UiPath.Activities.Api.Base;

namespace Super.AppInsights.Activities;

/// <summary>Only fixed configuration messages from this exception may reach the Robot log.</summary>
internal sealed class AppInsightsIdentityException(string message) : ArgumentException(message);

internal static class AppInsightsIdentity
{
    internal const string SecretVariable = "SUPER_APPINSIGHTS_CLIENT_SECRET";
    internal const string SecretKey = "Super.AppInsights.ClientSecret";

    private enum Authentication { ConnectionString, ManagedIdentity, ServicePrincipal }
    private sealed record Cloud(string Suffix, string Monitor, Uri Authority);
    private static readonly Cloud Public = new("applicationinsights.azure.com", "monitor.azure.com", AzureAuthorityHosts.AzurePublicCloud);
    private static readonly Cloud[] Clouds =
    [
        Public,
        new("applicationinsights.us", "monitor.azure.us", AzureAuthorityHosts.AzureGovernment),
        new("applicationinsights.azure.cn", "monitor.azure.cn", AzureAuthorityHosts.AzureChina),
    ];

    // Both entry points take the validated name=value pairs returned by AppInsightsConnection.
    // The exporter appends "/.default" literally. Preserve a resource's explicit audience,
    // including its trailing slash, and let the exporter choose its own public default.
    internal static string NormalizeAudience(AppInsightsSettings settings, string connection)
    {
        if (Mode(settings) == Authentication.ConnectionString) return connection;
        var cloud = ResolveCloud(connection, out var fields);
        if (cloud == Public || fields.ContainsKey("AADAudience")) return connection;
        return $"{connection.TrimEnd(';')};AADAudience=https://{cloud.Monitor}";
    }

    internal static TokenCredential? Create(AppInsightsSettings settings, string connection,
        IActivitiesSettingsReader? configuration = null, HttpPipelineTransport? transport = null)
    {
        // Ask only the run resolver for secrets. Raw Studio readers can supply non-secret
        // defaults but cannot opt themselves into credential reads. Explicit hosts without
        // a resolver retain the process environment convention.
#pragma warning disable SUPEREXP001
        if (configuration is IConfigurationResolver resolver)
            return Create(settings, connection, _ => resolver.Resolve(SecretKey, secret: true)?.GetValue(), transport);
#pragma warning restore SUPEREXP001
        return Create(settings, connection, Environment.GetEnvironmentVariable, transport);
    }

    internal static bool RequiresCredential(AppInsightsSettings settings) => Mode(settings) != Authentication.ConnectionString;

    internal static TokenCredential? Create(AppInsightsSettings settings, string connection,
        Func<string, string?> readVariable, HttpPipelineTransport? transport = null)
    {
        var mode = Mode(settings);
        if (mode == Authentication.ConnectionString) return null;
        var cloud = ResolveCloud(connection, out _);
        if (mode == Authentication.ManagedIdentity)
        {
            var identity = string.IsNullOrWhiteSpace(settings.ClientId)
                ? ManagedIdentityId.SystemAssigned
                : ManagedIdentityId.FromUserAssignedClientId(ClientId(settings.ClientId));
            var options = new ManagedIdentityCredentialOptions(identity);
            if (transport != null) options.Transport = transport;
            return new ManagedIdentityCredential(options);
        }

        if (!Guid.TryParseExact(settings.TenantId, "D", out var tenant) || tenant == Guid.Empty)
            throw new AppInsightsIdentityException("Set Tenant ID to the directory tenant GUID for ServicePrincipal.");
        var clientId = ClientId(settings.ClientId);
        var secret = readVariable(SecretVariable);
        if (string.IsNullOrWhiteSpace(secret) || secret.TrimStart().StartsWith("asset:", StringComparison.OrdinalIgnoreCase))
            throw new AppInsightsIdentityException($"Supply {SecretVariable} or a client secret through Super Initialize for ServicePrincipal.");

        var principal = new ClientSecretCredentialOptions { AuthorityHost = cloud.Authority };
        if (transport != null) principal.Transport = transport;
        return new ClientSecretCredential(tenant.ToString(), clientId, secret, principal);
    }

    private static Authentication Mode(AppInsightsSettings settings) => settings.Authentication?.Trim().ToUpperInvariant() switch
    {
        "CONNECTIONSTRING" => Authentication.ConnectionString,
        "MANAGEDIDENTITY" => Authentication.ManagedIdentity,
        "SERVICEPRINCIPAL" => Authentication.ServicePrincipal,
        _ => throw new AppInsightsIdentityException("Set Authentication to ConnectionString, ManagedIdentity or ServicePrincipal."),
    };

    private static string ClientId(string? value)
        => Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty
            ? id.ToString()
            : throw new AppInsightsIdentityException("Set Client ID to the application or managed identity client GUID.");

    private static Cloud ResolveCloud(string connection, out Dictionary<string, string> fields)
    {
        fields = new(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in connection.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !fields.TryAdd(parts[0], parts[1]))
                throw new AppInsightsIdentityException("Check the connection string for malformed or duplicate fields.");
        }

        // A bearer credential is valid only for its intended service and cloud. Custom proxies
        // are supported in ConnectionString mode, where the exporter sends no bearer token.
        var suffix = fields.GetValueOrDefault("EndpointSuffix")?.ToLowerInvariant();
        var host = fields.TryGetValue("IngestionEndpoint", out var url) ? Host(url) : null;
        var cloud = Clouds.FirstOrDefault(c =>
            (suffix == null || suffix == c.Suffix) && (host == null || IsIngestion(host, c)));
        if (cloud == null)
            throw new AppInsightsIdentityException("Use an official Application Insights ingestion endpoint and matching EndpointSuffix for Microsoft Entra authentication.");

        var audience = "https://" + cloud.Monitor;
        if (fields.TryGetValue("AADAudience", out var supplied) &&
            !supplied.Equals(audience, StringComparison.OrdinalIgnoreCase) &&
            !supplied.Equals(audience + "/", StringComparison.OrdinalIgnoreCase))
            throw new AppInsightsIdentityException("AADAudience must match the Azure Monitor audience for the ingestion cloud.");

        foreach (var name in new[] { "LiveEndpoint", "ProfilerEndpoint", "SnapshotEndpoint" })
        {
            if (!fields.TryGetValue(name, out var value)) continue;
            var service = Host(value);
            if (cloud == Public && name == "LiveEndpoint" &&
                service is "rt.applicationinsights.microsoft.com" or "rt.services.visualstudio.com") continue;
            if (!service.EndsWith("." + cloud.Suffix, StringComparison.Ordinal) &&
                !service.EndsWith("." + cloud.Monitor, StringComparison.Ordinal))
                throw new AppInsightsIdentityException("Use Application Insights service endpoints from the same cloud as ingestion.");
        }
        return cloud;
    }

    private static bool IsIngestion(string host, Cloud cloud)
    {
        if (cloud == Public && host is "dc.services.visualstudio.com" or "dc.applicationinsights.microsoft.com") return true;
        if (host == "dc." + cloud.Suffix) return true;
        // Match a single region label followed by the ingestion service name.
        var service = host[(host.IndexOf('.') + 1)..];
        return service == "in." + cloud.Suffix || service == "dc." + cloud.Suffix || service == "in.ai." + cloud.Monitor;
    }

    private static string Host(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.PathAndQuery != "/" || uri.Fragment.Length != 0)
            throw new AppInsightsIdentityException("Microsoft Entra authentication requires an Azure HTTPS endpoint on port 443 without a path.");
        return uri.Host.ToLowerInvariant();
    }
}
