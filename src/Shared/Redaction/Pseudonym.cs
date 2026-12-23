using System.Security.Cryptography;
using System.Text;

namespace Super.Shared;

// The redaction stage and Hash for Join compile this file, so a hash from a workflow matches the
// one in telemetry. Stored hashes depend on the format. Never change it.
internal static class Pseudonym
{
    internal const int KeySize = 32;

    internal static bool TryReadKey(ReadOnlySpan<char> base64, Span<byte> key) =>
        Convert.TryFromBase64Chars(base64, key, out int size) && size == KeySize;

    internal static string Create(ReadOnlySpan<byte> key, ReadOnlySpan<char> value)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(value)];
        try
        {
            Encoding.UTF8.GetBytes(value, bytes);
            return "[hmac:" + Convert.ToHexString(HMACSHA256.HashData(key, bytes)).ToLowerInvariant() + "]";
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
