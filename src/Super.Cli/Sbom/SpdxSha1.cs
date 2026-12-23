using System.Security.Cryptography;

namespace Super.Cli.Sbom;

// SPDX 2.3 requires a SHA-1 for every listed file and builds the package verification
// code from SHA-1 values. This is the only shipped code that may use SHA-1.
// See docs/security/cryptography.md#sha-1-in-spdx-reports.
internal static class SpdxSha1
{
    internal static string Hash(Stream content)
    {
#pragma warning disable CA5350 // The format fixes the algorithm. SHA-256 is written next to it.
        return Convert.ToHexStringLower(SHA1.HashData(content));
#pragma warning restore CA5350
    }
}
