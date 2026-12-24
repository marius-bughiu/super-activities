using System.Security.Cryptography;

namespace Super.SecOps.Activities;

// STIX 2.1 names an observable by a version 5 UUID, and RFC 9562 builds that from SHA-1. Every other tool
// computes the same name, so no other hash can replace it. This is the only code here that may use SHA-1.
// See docs/security/cryptography.md#sha-1-in-stix-identifiers.
internal static class StixSha1
{
    internal static byte[] Hash(byte[] name)
    {
#pragma warning disable CA5350 // The format fixes the algorithm. Nothing trusts the result.
        return SHA1.HashData(name);
#pragma warning restore CA5350
    }
}
