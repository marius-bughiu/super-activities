using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using Super.Shared;

namespace Super.DataProtection.Activities;

internal static class DataKey
{
    internal const string Description = "Base64 text of 32 random bytes, for example the password of a Credential asset. " +
        "Every job that has to read or compare the results needs the same key.";

    /// <summary>Returns the bytes of the key. The caller clears them.</summary>
    internal static byte[] Read(SecureString? secret)
    {
        if (secret == null) throw new ArgumentNullException("Key", "Bind Key to the password of a Credential asset.");
        var text = new char[secret.Length];
        var key = new byte[Pseudonym.KeySize];
        var copy = Marshal.SecureStringToGlobalAllocUnicode(secret);
        try { Marshal.Copy(copy, text, 0, text.Length); }
        finally { Marshal.ZeroFreeGlobalAllocUnicode(copy); }
        try
        {
            if (!Pseudonym.TryReadKey(text, key))
                throw new ArgumentException("Key must be the Base64 text of exactly 32 random bytes.", "Key");
            if (Guessable(key))
                throw new ArgumentException("Key is too easy to guess. Create 32 random bytes instead of encoding a password or a repeated value.", "Key");
            return key;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(key);
            throw;
        }
        finally { Array.Clear(text); }
    }

    // Random bytes fail one of these checks less than once in 10^13 keys. See docs/token-format.md.
    private static bool Guessable(byte[] key) =>
        key.Distinct().Count() < 16 || key.All(static value => value is >= 0x20 and <= 0x7E);
}
