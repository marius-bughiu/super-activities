using System.Security.Cryptography;
using System.Text;

namespace Super.Coordination.Activities;

/// <summary>
/// Turns a resource name into a key that fits every backend and keeps business data out of the store.
/// All releases must agree on this format, or old and new jobs would no longer exclude each other.
/// </summary>
internal static class ResourceKey
{
    internal static string Create(string primitive, string name) => $"super:{primitive}:{Hash(name)}";

    /// <summary>Enough of the hash to match a log line with a key in the store.</summary>
    internal static string Short(string key) => key[(key.LastIndexOf(':') + 1)..][..12];

    private static string Hash(string name) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name))).ToLowerInvariant();
}
