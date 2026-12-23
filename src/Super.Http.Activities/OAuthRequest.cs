using System.Net;
using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Super.Extensions;

namespace Super.Http.Activities;

// Populated synchronously on the workflow thread. No activity context or
// resolver is accessible to the worker or stored in the executor cache.
internal sealed class OAuthRequest
{
    internal Uri Endpoint { get; init; } = null!;
    internal string Client { get; init; } = null!;
    internal HttpProfile Profile { get; init; } = null!;
    internal OAuthGrant Grant { get; init; }
    internal OAuthClientAuthentication Authentication { get; init; }
    internal string Scopes { get; init; } = "";
    internal string? Secret { get; init; }
    internal string? Refresh { get; init; }
    internal string? Assertion { get; init; }
    internal string? DeviceUrl { get; init; }
    internal Guid? AttendedWorkflow { get; init; }
    internal string? Pfx { get; init; }
    internal SecureString? Password { get; init; }
    internal string? Thumbprint { get; init; }
    internal bool MachineStore { get; init; }
    internal string? KeyId { get; init; }
    internal string? Audience { get; init; }
    internal OAuthSigningAlgorithm SigningAlgorithm { get; init; }
    internal bool MutualTls { get; init; }
    internal bool Disk { get; init; }
    internal int Skew { get; init; } = 60;

    // Keep provider-specific query parameters. OAuth fields belong in the
    // POST body or Authorization header, never in the identity endpoint URL.
    private static readonly HashSet<string> OAuthFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "grant_type", "client_id", "client_secret", "client_assertion_type", "client_assertion",
        "assertion", "scope", "refresh_token", "access_token", "device_code", "user_code",
        "code", "code_verifier", "username", "password"
    };

    private static bool HasOAuthFields(Uri endpoint)
    {
        if (endpoint.Query.Length <= 1) return false;
        foreach (string field in endpoint.Query[1..].Split('&', ';'))
            if (OAuthFields.Contains(WebUtility.UrlDecode(field.Split('=', 2)[0]))) return true;
        return false;
    }

    internal static Uri Https(string? input)
    {
        if (input is not { Length: > 0 and <= 2048 } || input.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
            input.Contains('\\') || input.Contains('#') || !Uri.TryCreate(input, UriKind.Absolute, out var url) ||
            url.Scheme != Uri.UriSchemeHttps || url.Host.Length == 0 || url.UserInfo.Length != 0 ||
            !input.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || input[8..].Split('/', '?')[0].Contains('@'))
            throw OAuthFailure.Invalid();
        return url;
    }

    internal static bool ValidScopes(string value) =>
        value.Length <= 4096 && (value.Length == 0 || (value[0] != ' ' && value[^1] != ' ' && !value.Contains("  ") &&
        value.All(c => c is >= ' ' and <= '~' and not '"' and not '\\')));

    internal static string? Read(SecureString? input) => input == null ? null : new NetworkCredential("", input).Password;

    internal void Validate()
    {
        bool signing = Authentication == OAuthClientAuthentication.PrivateKeyJwt;
        bool secret = Authentication is OAuthClientAuthentication.Basic or OAuthClientAuthentication.ClientSecretPost;
        bool certificate = signing || MutualTls;
        if (Endpoint == null || HasOAuthFields(Endpoint) || !Enum.IsDefined(Grant) || !Enum.IsDefined(Authentication) ||
            !Enum.IsDefined(SigningAlgorithm) ||
            string.IsNullOrWhiteSpace(Client) || Client.Length > 1024 || Client.Any(char.IsControl) ||
            !ValidScopes(Scopes) || Skew is < 0 or > 3600 ||
            !Matches(Secret, secret) || !Matches(Refresh, Grant == OAuthGrant.RefreshToken) ||
            !Matches(Assertion, Grant == OAuthGrant.JwtBearer) ||
            (Grant == OAuthGrant.ClientCredentials && Authentication == OAuthClientAuthentication.None && !MutualTls) ||
            (Grant == OAuthGrant.DeviceCode) != (DeviceUrl != null) ||
            certificate != (Thumbprint != null || Pfx != null) || (Pfx == null && Password != null) ||
            (Thumbprint == null && MachineStore) ||
            (!signing && (KeyId != null || Audience != null || SigningAlgorithm != default)) ||
            Audience is { Length: > 2048 } || Audience?.Any(char.IsControl) == true)
            throw OAuthFailure.Invalid();
        if (Grant == OAuthGrant.DeviceCode)
        {
            if (AttendedWorkflow is null || AttendedWorkflow == Guid.Empty) throw OAuthFailure.Attended();
            var device = Https(DeviceUrl);
            if (Disk || Authentication != OAuthClientAuthentication.None || MutualTls || HasOAuthFields(device) ||
                device.GetLeftPart(UriPartial.Authority) != Endpoint.GetLeftPart(UriPartial.Authority))
                throw OAuthFailure.Invalid();
        }
        if (Disk && !OperatingSystem.IsWindows()) throw OAuthFailure.Caching();

        static bool Matches(string? value, bool expected) => expected
            ? value is { Length: > 0 and <= 16384 } && !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl)
            : value == null;
    }

    internal string CacheKey(X509Certificate2? certificate) => CacheKey(Thumbprint256(certificate), Refresh);

    private static string? Thumbprint256(X509Certificate2? certificate) =>
        certificate?.GetCertHashString(HashAlgorithmName.SHA256);

    private string CacheKey(string? certificate, string? refresh)
    {
        // Use exact values and field boundaries. Never expose this identifier
        // in filenames or logs. The disk cache protects it with the tokens.
        byte[] fields = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Url = Endpoint.OriginalString, Client, Grant, Authentication, Scopes, Secret, Refresh = refresh, Assertion,
            DeviceUrl, AttendedWorkflow, KeyId, Audience, SigningAlgorithm, MutualTls, Profile.StoragePartition,
            Certificate = certificate
        });
        try { return Convert.ToHexString(SHA256.HashData(fields)); }
        finally { CryptographicOperations.ZeroMemory(fields); }
    }

    internal async Task<OAuthResult> GetAsync(OAuthCache cache, CancellationToken cancellation)
    {
        Validate();
        var certificate = Pfx != null || Thumbprint != null
            ? OAuthCertificate.Load(Pfx, Password, Thumbprint,
                MachineStore ? StoreLocation.LocalMachine : StoreLocation.CurrentUser, MutualTls)
            : null;
        bool transferred = false;
        try
        {
            string? identity = Thumbprint256(certificate);
            return await cache.GetAsync(CacheKey(identity, Refresh), Disk, TimeSpan.FromSeconds(Skew), token =>
            {
                transferred = true;
                return AcquireAsync(certificate, token);
            }, cancellation, NextKey).ConfigureAwait(false);

            // The workflow stores a rotated refresh token and presents it on the next call.
            string? NextKey(OAuthResult result) => Grant == OAuthGrant.RefreshToken && result.RefreshToken is { } next
                ? CacheKey(identity, next) : null;
        }
        finally { if (!transferred) certificate?.Dispose(); }
    }

    // A shared acquisition can outlive the caller that started it, so it owns the certificate.
    private async Task<OAuthResult> AcquireAsync(X509Certificate2? certificate, CancellationToken cancellation)
    {
        using (certificate)
        {
            using var client = MutualTls ? Profile.CreateIdentityClient(certificate!) : Profile.CreateIdentityClient();
            client.MaxResponseContentBufferSize = OAuthProtocol.BodyLimit;
            return await new OAuthProtocol(client).AcquireAsync(this, certificate, cancellation).ConfigureAwait(false);
        }
    }
}
