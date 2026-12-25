using System.Globalization;
using System.Net;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Extensions;
using Super.Http.Activities;

namespace Super.Shared;

/// <summary>
/// Tokens for Azure services. With a tenant it signs in as a registered application with a secret, a certificate or
/// the token of another identity provider. Without one it asks the machine for a managed identity: App Service and
/// Functions, a server with Azure Arc or an Azure VM.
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
    /// <summary>The application. For a managed identity only needed if the machine has several.</summary>
    internal string? ClientId { get; init; }
    internal string? Secret { get; init; }
    internal string? Thumbprint { get; init; }
    internal bool MachineStore { get; init; }
    internal string? PfxPath { get; init; }
    internal SecureString? PfxPassword { get; init; }
    /// <summary>File with a token of a federated identity provider, which replaces it before it expires.</summary>
    internal string? TokenFile { get; init; }
    /// <summary>Reads the variables with which Azure announces a managed identity. Tests replace it.</summary>
    internal Func<string, string?> Variable { get; init; } = Environment.GetEnvironmentVariable;
    /// <summary>Where the agent of Azure Arc puts the proof that a process may ask for a token.</summary>
    internal string ArcFolder { get; init; } = OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AzureConnectedMachineAgent", "Tokens")
        : "/var/opt/azcmagent/tokens";
    /// <summary>Replaces the network in tests.</summary>
    internal Func<OAuthRequest, CancellationToken, Task<OAuthResult>>? Exchange { get; init; }

    internal void Validate()
    {
        if (TenantId == null)
        {
            if (Secret != null || Thumbprint != null || PfxPath != null || TokenFile != null) throw new FormatException("A client credential needs a tenant.");
            return;
        }
        // Both names become part of an address.
        if (!Regex.IsMatch(TenantId, @"\A[A-Za-z0-9.-]{1,253}\z")) throw new FormatException("Check the tenant.");
        if (TokenFile == null) Request("https://storage.azure.com").Validate();
        else if (string.IsNullOrWhiteSpace(ClientId) || Secret != null || Thumbprint != null || PfxPath != null || PfxPassword != null)
            throw new FormatException("A federated token needs the application and no other credential.");
    }

    /// <summary>Whether the same request for a token can succeed later.</summary>
    internal static bool IsTransient(Exception error) => error switch
    {
        OAuthFailure failure => failure.Transient,
        // Microsoft lists 404, 410, 429 and 5xx as answers of a metadata service that starts or is updated.
        HttpRequestException { StatusCode: { } status } =>
            status is HttpStatusCode.NotFound or HttpStatusCode.RequestTimeout or HttpStatusCode.Gone or HttpStatusCode.TooManyRequests || (int)status >= 500,
        _ => error is HttpRequestException or IOException or OperationCanceledException
    };

    /// <summary>How long whoever issues the token asked to wait.</summary>
    internal static TimeSpan? RetryAfter(Exception error) => (error as OAuthFailure)?.RetryAfter ?? (error as CloudRefusal)?.RetryAfter;

    internal async Task<string> TokenAsync(string resource, CancellationToken cancellation)
    {
        if (TenantId == null || TokenFile != null)
        {
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(resource)));
            return (await _cache.GetAsync(key, disk: false, TimeSpan.FromMinutes(5),
                token => TokenFile != null ? FederatedAsync(resource, token) : ManagedAsync(resource, token), cancellation)
                .ConfigureAwait(false)).AccessToken;
        }
        var request = Request(resource);
        return (await (Exchange?.Invoke(request, cancellation) ?? request.GetAsync(_cache, cancellation)).ConfigureAwait(false)).AccessToken;
    }

    private Uri Endpoint => OAuthEndpoint.Https($"{Authority}/{TenantId}/oauth2/v2.0/token");

    private OAuthRequest Request(string resource) => new()
    {
        Endpoint = Endpoint,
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

    // https://learn.microsoft.com/entra/identity-platform/v2-oauth2-client-creds-grant-flow
    private async Task<OAuthResult> FederatedAsync(string resource, CancellationToken cancellation)
    {
        string assertion;
        // The issuer replaces the file, so each request reads it again.
        try { assertion = Encoding.ASCII.GetString(await ReadSmallAsync(TokenFile!, cancellation).ConfigureAwait(false)).Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new OAuthFailure("Cannot read the file with the federated token.",
                transient: ex is IOException and not (FileNotFoundException or DirectoryNotFoundException));
        }
        if (!Regex.IsMatch(assertion, @"\A[A-Za-z0-9_=-]+(\.[A-Za-z0-9_=-]+){2}\z")) throw new OAuthFailure("The file with the federated token holds no JSON Web Token.");
        string scope = resource + "/.default";
        var start = DateTimeOffset.UtcNow;
        var reply = await new OAuthEndpoint(_identity).PostAsync(Endpoint, new()
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = ClientId!,
            ["scope"] = scope,
            ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
            ["client_assertion"] = assertion
        }, null, cancellation).ConfigureAwait(false);
        return OAuthEndpoint.Token(reply, scope, start, DateTimeOffset.UtcNow);
    }

    // https://learn.microsoft.com/azure/app-service/overview-managed-identity
    // https://learn.microsoft.com/azure/azure-arc/servers/managed-identity-authentication
    // https://learn.microsoft.com/entra/identity/managed-identities-azure-resources/how-to-use-vm-token
    private async Task<OAuthResult> ManagedAsync(string resource, CancellationToken cancellation)
    {
        string? local = Variable("IDENTITY_ENDPOINT"), secret = Variable("IDENTITY_HEADER");
        bool hosted = local != null && secret != null, arc = !hosted && local != null && Variable("IMDS_ENDPOINT") != null;
        string address = hosted || arc ? local! : "http://169.254.169.254/metadata/identity/oauth2/token";
        // The proof of Azure Arc must not leave this machine.
        if (!Uri.TryCreate(address, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https") || arc && !endpoint.IsLoopback)
            throw new OAuthFailure("IDENTITY_ENDPOINT of this machine is not valid.");
        address += $"?api-version={(hosted ? "2019-08-01" : arc ? "2020-06-01" : "2018-02-01")}&resource=" + Uri.EscapeDataString(resource);
        if (ClientId != null) address += "&client_id=" + Uri.EscapeDataString(ClientId);

        HttpRequestMessage Request(string? proof)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, address);
            // Without validation, because an exception would repeat the value.
            if (hosted) request.Headers.TryAddWithoutValidation("X-IDENTITY-HEADER", secret);
            else request.Headers.Add("Metadata", "true");
            if (proof != null) request.Headers.TryAddWithoutValidation("Authorization", "Basic " + proof);
            return request;
        }

        var start = DateTimeOffset.UtcNow;
        string? proof = null;
        if (arc)
        {
            using var question = Request(null);
            using var challenge = await _identity.SendAsync(question, cancellation).ConfigureAwait(false);
            if (challenge.StatusCode != HttpStatusCode.Unauthorized) throw new CloudRefusal("The service sent no challenge.", challenge);
            proof = await ArcProofAsync(challenge, cancellation).ConfigureAwait(false);
        }
        using var final = Request(proof);
        var reply = await CloudJson.SendAsync(_identity, final, cancellation).ConfigureAwait(false);
        // The agent of Azure Arc can ignore the choice and answer for the identity of the machine.
        if (arc && ClientId != null && !(reply.TryGetProperty("client_id", out var id) && ClientId.Equals(id.ToString(), StringComparison.OrdinalIgnoreCase)))
            throw new OAuthFailure("Azure Arc did not confirm the requested identity. Its agent supports user-assigned identities only as a preview.");
        long Seconds(string name) => long.Parse(reply.GetProperty(name).ToString(), NumberStyles.None, CultureInfo.InvariantCulture);
        // App Service sends the time only.
        var expires = reply.TryGetProperty("expires_in", out _) ? start.AddSeconds(Seconds("expires_in")) : DateTimeOffset.FromUnixTimeSeconds(Seconds("expires_on"));
        return new(reply.GetProperty("access_token").GetString()!, expires, "", null);
    }

    // Only members of a local group can read the file that the agent names. A name outside of its folder would send
    // another file of this machine to whoever answered.
    private async Task<string> ArcProofAsync(HttpResponseMessage challenge, CancellationToken cancellation)
    {
        const string Realm = "Basic realm=";
        string? path = challenge.Headers.TryGetValues("WWW-Authenticate", out var values)
            ? values.FirstOrDefault(value => value.StartsWith(Realm, StringComparison.OrdinalIgnoreCase))?[Realm.Length..].Trim('"') : null;
        var names = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (path == null || !Path.IsPathFullyQualified(path) || !string.Equals(Path.GetFullPath(path), path, names) ||
            !string.Equals(Path.GetDirectoryName(path), ArcFolder, names) || Path.GetExtension(path) != ".key")
            throw new OAuthFailure("The agent of Azure Arc sent no valid challenge.");
        try
        {
            string proof = Encoding.UTF8.GetString(await ReadSmallAsync(path, cancellation).ConfigureAwait(false)).TrimEnd();
            return proof.Length > 0 && proof.All(static c => c is >= '!' and <= '~') ? proof : throw new OAuthFailure("The agent of Azure Arc sent no valid challenge.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new OAuthFailure("The Robot user cannot read the key file of Azure Arc. " +
                "Add it to the local group Hybrid Agent Extension Applications on Windows or himds on Linux.");
        }
    }

    private static async Task<byte[]> ReadSmallAsync(string path, CancellationToken cancellation)
    {
        const int Limit = 16 * 1024;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[Limit + 1];
        int length = 0;
        for (int read; length <= Limit && (read = await stream.ReadAsync(buffer.AsMemory(length), cancellation).ConfigureAwait(false)) > 0;) length += read;
        return length <= Limit ? buffer[..length] : throw new InvalidDataException();
    }
}
