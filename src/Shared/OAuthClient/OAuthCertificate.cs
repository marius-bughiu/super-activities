using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Super.Extensions;

namespace Super.Http.Activities;

internal static class OAuthCertificate
{
    // The caller owns the returned certificate and keeps it alive through the request.
    internal static X509Certificate2 Load(string? pfxPath, SecureString? password, string? thumbprint,
        StoreLocation storeLocation, bool mutualTls)
    {
        X509Certificate2? certificate = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(pfxPath))
            {
                if (!string.IsNullOrWhiteSpace(thumbprint)) throw new ArgumentException();
                certificate = ReadPfx(pfxPath, password, mutualTls);
            }
            else
            {
                if (password != null || thumbprint is not { Length: 40 } || !thumbprint.All(Uri.IsHexDigit) ||
                    storeLocation is not (StoreLocation.CurrentUser or StoreLocation.LocalMachine) ||
                    !OperatingSystem.IsWindows()) throw new ArgumentException();

                using var store = new X509Store(StoreName.My, storeLocation);
                store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                var certificates = store.Certificates;
                try { certificate = Select(certificates, thumbprint); }
                finally { foreach (var item in certificates) item.Dispose(); }
            }

            CheckUsage(certificate, DateTimeOffset.UtcNow);
            // HasPrivateKey alone doesn't establish that the Robot can open the key.
            using var rsa = certificate.GetRSAPrivateKey();
            if (rsa == null)
            {
                using var ec = certificate.GetECDsaPrivateKey();
                if (ec is not { KeySize: >= 256 }) throw new ArgumentException();
            }
            else if (rsa.KeySize < 2048) throw new ArgumentException();
            return certificate;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            certificate?.Dispose();
            // Provider and filesystem errors can disclose certificate and account details.
            throw new ArgumentException("Check the OAuth certificate source, password, validity and private key access.");
        }
    }

    // Duplicate thumbprints are ambiguous. The store's certificates can be disposed after selection.
    internal static X509Certificate2 Select(X509Certificate2Collection certificates, string thumbprint) =>
        new(certificates.Single(c => c.Thumbprint.Equals(thumbprint, StringComparison.OrdinalIgnoreCase)));

    private static X509Certificate2 ReadPfx(string path, SecureString? password, bool mutualTls)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith("//", StringComparison.Ordinal) ||
            path.StartsWith(@"\\", StringComparison.Ordinal)) throw new ArgumentException();
        var file = new FileInfo(path);
        if (OperatingSystem.IsWindows())
        {
            string root = file.Directory!.Root.FullName;
            if (root.Length != 3 || new DriveInfo(root).DriveType == DriveType.Network) throw new ArgumentException();
            for (var directory = file.Directory; directory != null; directory = directory.Parent)
                if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new ArgumentException();
        }
        if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new ArgumentException();

        using var input = new BinaryReader(file.OpenRead());
        long length = input.BaseStream.Length;
        if (length is < 1 or > 1_048_576) throw new ArgumentException();
        byte[] bytes = input.ReadBytes((int)length);
        try
        {
            if (bytes.Length != length || X509Certificate2.GetCertContentType(bytes) != X509ContentType.Pfx)
                throw new ArgumentException();
            // Keep the key in memory. Windows Schannel needs a named key for mTLS, so that
            // import writes a key file until the certificate is disposed. macOS supports
            // only its temporary keychain.
            var flags = OperatingSystem.IsMacOS() ? X509KeyStorageFlags.DefaultKeySet :
                OperatingSystem.IsWindows() && mutualTls ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet;
            return new X509Certificate2(bytes, password, flags);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static void CheckUsage(X509Certificate2 certificate, DateTimeOffset now)
    {
        if (!certificate.HasPrivateKey || now.UtcDateTime < certificate.NotBefore.ToUniversalTime() ||
            now.UtcDateTime >= certificate.NotAfter.ToUniversalTime() ||
            certificate.Extensions.OfType<X509KeyUsageExtension>()
                .Any(extension => !extension.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature)))
            throw new ArgumentException();
    }

    // RFC 7523 client authentication. The audience is the authorization server's exact identifier.
    internal static string CreateAssertion(X509Certificate2 certificate, string clientId, string audience,
        string? keyId, OAuthSigningAlgorithm algorithm, DateTimeOffset now)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(clientId) || clientId.Any(char.IsControl) ||
                string.IsNullOrWhiteSpace(audience) || audience.Any(char.IsControl) ||
                keyId != null && (keyId.Length is < 1 or > 128 ||
                    keyId.Any(c => c is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9'
                        or '-' or '_' or '.' or '~'))))
                throw new ArgumentException();
            CheckUsage(certificate, now);
            using var key = certificate.GetRSAPrivateKey();
            if (key is not { KeySize: >= 2048 }) throw new ArgumentException();

            var header = new Dictionary<string, string>
            {
                ["alg"] = algorithm.ToString(),
                ["typ"] = "JWT",
                ["x5t#S256"] = Base64Url(certificate.GetCertHash(HashAlgorithmName.SHA256))
            };
            if (keyId != null) header.Add("kid", keyId);
            long issued = now.ToUnixTimeSeconds();
            var claims = new
            {
                iss = clientId, sub = clientId, aud = audience, jti = Guid.NewGuid(),
                iat = issued, nbf = issued,
                exp = Math.Min(issued + 60, new DateTimeOffset(certificate.NotAfter).ToUnixTimeSeconds())
            };
            string input = Base64Url(JsonSerializer.SerializeToUtf8Bytes(header)) + "." +
                Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims));
            byte[] signature = key.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256,
                algorithm == OAuthSigningAlgorithm.PS256 ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1);
            return input + "." + Base64Url(signature);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            throw new ArgumentException("Check the OAuth client ID, audience, key ID and RSA signing certificate.");
        }
    }

    private static string Base64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
