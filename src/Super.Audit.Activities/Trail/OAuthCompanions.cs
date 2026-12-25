// The parts of the HTTP package that the shared OAuth client names and the audit trail does not use. They stay
// internal here, because the enums are public API of M.Super.Http.Activities.
using Super.Shared;

namespace Super.Http.Activities;

internal enum OAuthGrant { ClientCredentials, RefreshToken, JwtBearer, DeviceCode }

internal enum OAuthClientAuthentication { Basic, ClientSecretPost, PrivateKeyJwt, None }

internal enum OAuthSigningAlgorithm { PS256, RS256 }

internal static class DeviceAuthorization
{
    internal static void Prompt(Uri verification, string code, int seconds) => throw OAuthFailure.Attended();
}

// Tokens of the trail stay in memory.
internal sealed class OAuthDisk(string? testRoot)
{
    internal string? Root { get; } = testRoot;
    internal OAuthResult? Read(string key) => throw OAuthFailure.Caching();
    internal void Write(string[] keys, OAuthResult result, DateTimeOffset now) => throw OAuthFailure.Caching();
    internal void Clear() => throw OAuthFailure.Caching();
}
