using System.Globalization;
using System.Security;
using System.Text.RegularExpressions;
using Super.Extensions;
using Super.Http.Activities;

namespace Super.Shared;

/// <summary>
/// Tokens for Azure services. With a tenant it signs in as a registered application, with a secret or a
/// certificate. Without one it asks the instance metadata service of an Azure VM for a managed identity.
/// </summary>
internal sealed class AzureCredential
{
    // One token request can serve several sinks of the run.
    private readonly OAuthCache _cache = new();
    private readonly HttpProfile _profile;
    private readonly HttpClient _identity;

    internal AzureCredential(HttpProfile profile, HttpClient identity) => (_profile, _identity) = (profile, identity);

    internal string Authority { get; init; } = "https://login.microsoftonline.com";
    internal string? TenantId { get; init; }
    /// <summary>The application. For a managed identity only needed if the VM has several.</summary>
    internal string? ClientId { get; init; }
    internal string? Secret { get; init; }
    internal string? Thumbprint { get; init; }
    internal bool MachineStore { get; init; }
    internal string? PfxPath { get; init; }
    internal SecureString? PfxPassword { get; init; }
    /// <summary>Replaces the network in tests.</summary>
    internal Func<OAuthRequest, CancellationToken, Task<OAuthResult>>? Exchange { get; init; }

    internal void Validate()
    {
        if (TenantId == null)
        {
            if (Secret != null || Thumbprint != null || PfxPath != null) throw new FormatException("A client credential needs a tenant.");
            return;
        }
        // Both names become part of an address.
        if (!Regex.IsMatch(TenantId, @"\A[A-Za-z0-9.-]{1,253}\z")) throw new FormatException("Check the tenant.");
        Request("https://storage.azure.com").Validate();
    }

    internal async Task<string> TokenAsync(string resource, CancellationToken cancellation)
    {
        if (TenantId == null)
        {
            string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(resource)));
            return (await _cache.GetAsync(key, disk: false, TimeSpan.FromMinutes(5), token => ManagedAsync(resource, token), cancellation)
                .ConfigureAwait(false)).AccessToken;
        }
        var request = Request(resource);
        return (await (Exchange?.Invoke(request, cancellation) ?? request.GetAsync(_cache, cancellation)).ConfigureAwait(false)).AccessToken;
    }

    private OAuthRequest Request(string resource) => new()
    {
        Endpoint = OAuthEndpoint.Https($"{Authority}/{TenantId}/oauth2/v2.0/token"),
        Client = ClientId!,
        Profile = _profile,
        Grant = OAuthGrant.ClientCredentials,
        Authentication = Secret != null ? OAuthClientAuthentication.ClientSecretPost : OAuthClientAuthentication.PrivateKeyJwt,
        SigningAlgorithm = OAuthSigningAlgorithm.PS256,
        Scopes = resource + "/.default",
        Secret = Secret,
        Thumbprint = Thumbprint,
        MachineStore = MachineStore,
        Pfx = PfxPath,
        Password = PfxPassword,
        Skew = 300
    };

    // https://learn.microsoft.com/entra/identity/managed-identities-azure-resources/how-to-use-vm-token
    private async Task<OAuthResult> ManagedAsync(string resource, CancellationToken cancellation)
    {
        string address = "http://169.254.169.254/metadata/identity/oauth2/token?api-version=2018-02-01&resource=" + Uri.EscapeDataString(resource);
        if (ClientId != null) address += "&client_id=" + Uri.EscapeDataString(ClientId);
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Add("Metadata", "true");
        var start = DateTimeOffset.UtcNow;
        var reply = await CloudJson.SendAsync(_identity, request, cancellation).ConfigureAwait(false);
        int seconds = int.Parse(reply.GetProperty("expires_in").ToString(), NumberStyles.None, CultureInfo.InvariantCulture);
        return new(reply.GetProperty("access_token").GetString()!, start.AddSeconds(seconds), "", null);
    }
}
