using System.Activities;
using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Super.Extensions;
using Super.Shared;

namespace Super.Http.Activities;

/// <summary>Inputs that several signature activities read in the same way.</summary>
internal static class SigningInput
{
    /// <summary>The body as bytes. Text stands for its UTF-8 bytes without a byte order mark.</summary>
    internal static byte[]? Body(byte[]? bytes, string? text) =>
        bytes != null && text != null ? throw new SignatureSettingsException("Set the body as bytes or as text, not both.")
            : bytes ?? (text == null ? null : System.Text.Encoding.UTF8.GetBytes(text));

    internal static int Seconds(int? value, int normal, int least, int most, string name) =>
        (value ?? normal) is var seconds && seconds >= least && seconds <= most ? seconds
            : throw new SignatureSettingsException($"{name} must be from {least} to {most} seconds.");

    /// <summary>Sign with the one key that the author set. The kind of key must match the algorithm.</summary>
    internal static byte[] Sign(JwtAlgorithm algorithm, byte[] data, string? secret, SecretEncoding encoding, string? pem,
        string? pfx, SecureString? password, string? thumbprint, StoreLocation store)
    {
        bool certificate = !string.IsNullOrWhiteSpace(pfx) || !string.IsNullOrWhiteSpace(thumbprint);
        if ((secret != null ? 1 : 0) + (pem != null ? 1 : 0) + (certificate ? 1 : 0) != 1)
            throw new SignatureSettingsException("Set one key: a shared secret, a PEM private key or a certificate.");
        if (algorithm.IsSecret() != (secret != null))
            throw new SignatureSettingsException("The key does not match the algorithm. HS algorithms need a shared secret, the others a private key.");
        if (secret != null) return JwtAlgorithms.Hmac(algorithm.Hash(), JwtAlgorithms.Secret(algorithm, secret, encoding), data);

        RSA? rsa = null;
        ECDsa? curve = null;
        X509Certificate2? holder = null;
        try
        {
            if (certificate)
            {
                holder = OAuthCertificate.Load(pfx, password, thumbprint, store, mutualTls: false);
                if (algorithm.IsCurve()) curve = holder.GetECDsaPrivateKey();
                else rsa = holder.GetRSAPrivateKey();
            }
            else if (algorithm.IsCurve()) (curve = ECDsa.Create()).ImportFromPem(pem);
            else (rsa = RSA.Create()).ImportFromPem(pem);

            if (rsa != null && algorithm.Fits(rsa)) return rsa.SignData(data, algorithm.Hash(), algorithm.Padding());
            if (curve != null && algorithm.Fits(curve)) return curve.SignData(data, algorithm.Hash());
        }
        // The message of a provider can disclose a path or an account.
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            throw new SignatureSettingsException(certificate
                ? "Cannot sign with the certificate. Check its source, password, validity, key and access."
                : "Cannot sign with the private key. Pass one PEM private key without a password.");
        }
        finally
        {
            rsa?.Dispose();
            curve?.Dispose();
            holder?.Dispose();
        }
        throw new SignatureSettingsException("The key does not match the algorithm. RSA needs 2048 to 8192 bits, and each ES algorithm its own curve.");
    }

    internal static SecureString Secure(string text)
    {
        var result = new SecureString();
        foreach (char ch in text) result.AppendChar(ch);
        result.MakeReadOnly();
        return result;
    }

    /// <summary>
    /// The network settings of the run. SUPER_DISABLED also turns off this settings reader. Then fail instead of
    /// sending a request through another proxy or trust store.
    /// </summary>
    internal static HttpProfile Profile(ActivityContext context)
    {
        try { return OutboundHttp.Resolve(SuperExtensions.SettingsForRun(context)).Profile; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            throw new SignatureSettingsException("Cannot read the outbound HTTP settings. Check Super.Extensions.OutboundHttp and the SUPER_DISABLED switch.");
        }
    }
}
