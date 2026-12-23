using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Super.Extensions;

/// <summary>Trust anchors and a client identity for a single outbound profile.</summary>
internal sealed class OutboundTls
{
    private readonly X509Certificate2Collection _roots = new();
    private readonly X509Certificate2Collection _issuers = new();
    private readonly X509Certificate2? _client;
    private readonly HttpProfileSettings _settings;

    internal OutboundTls(HttpProfileSettings settings, X509Certificate2? client)
    {
        _settings = settings;
        try
        {
            if (settings.CaBundle is { } path)
            {
                using var input = File.OpenRead(path);
                if (input.Length is < 1 or > 1_048_576) throw new ArgumentException();
                var certificates = new X509Certificate2Collection();
                using var reader = new StreamReader(input);
                certificates.ImportFromPem(reader.ReadToEnd());
                if (certificates.Count > 128) throw new ArgumentException();
                foreach (var certificate in certificates)
                {
                    if (certificate.Extensions.OfType<X509BasicConstraintsExtension>()
                        .SingleOrDefault()?.CertificateAuthority != true) throw new ArgumentException();
                    if (certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData))
                        _roots.Add(certificate);
                    else
                        _issuers.Add(certificate);
                }
                if (_roots.Count == 0) throw new ArgumentException();
            }
            if (client != null) _client = new X509Certificate2(client);
            else if (settings.ClientCertificate != null)
            {
                using var store = new X509Store(StoreName.My, settings.StoreLocation);
                store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                var matches = store.Certificates.Find(X509FindType.FindByThumbprint, settings.ClientCertificate, false);
                if (matches.Count != 1) throw new ArgumentException();
                _client = matches[0];
            }
            if (_client != null && (!_client.HasPrivateKey || DateTime.Now < _client.NotBefore ||
                DateTime.Now > _client.NotAfter)) throw new ArgumentException();
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            Release();
            throw new ArgumentException("Check the CA bundle and client certificate store, validity and private key access.");
        }
    }

    internal string? ClientId => _client?.GetCertHashString(HashAlgorithmName.SHA256);
    internal IEnumerable<string> TrustIdentities => _roots.Concat(_issuers)
        .Select(cert => cert.GetCertHashString(HashAlgorithmName.SHA256)).OrderBy(value => value, StringComparer.Ordinal);

    internal SslClientAuthenticationOptions Options(string? target = null, bool identity = false)
    {
        var options = new SslClientAuthenticationOptions { EnabledSslProtocols = _settings.Protocols };
        if (target != null) options.TargetHost = target;
        if (_roots.Count != 0) options.RemoteCertificateValidationCallback = Validate;
        if (!identity && _client != null)
            options.ClientCertificates = new X509CertificateCollection { new X509Certificate2(_client) };
        return options;
    }

    // SslClientAuthenticationOptions.CertificateChainPolicy isn't on net6.0.
    // Replace only chain trust. SslStream must still accept the server's name.
    private bool Validate(object sender, X509Certificate? certificate, X509Chain? presented, SslPolicyErrors errors)
    {
        if (certificate is not X509Certificate2 server || presented == null ||
            (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != 0) return false;
        using var chain = new X509Chain();
        var policy = chain.ChainPolicy;
        policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        policy.CustomTrustStore.AddRange(_roots);
        policy.ExtraStore.AddRange(_issuers);
        policy.ExtraStore.AddRange(presented.ChainPolicy.ExtraStore);
        foreach (var element in presented.ChainElements.Cast<X509ChainElement>().Skip(1))
            policy.ExtraStore.Add(element.Certificate);
        policy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1")); // TLS server authentication
        policy.RevocationMode = presented.ChainPolicy.RevocationMode;
        policy.DisableCertificateDownloads = true;
        return chain.Build(server);
    }

    // Only the factory releases unused candidates. Shared handlers own the
    // selected certificates for their entire lifetime.
    internal void Release()
    {
        _client?.Dispose();
        foreach (var certificate in _roots) certificate.Dispose();
        foreach (var certificate in _issuers) certificate.Dispose();
    }
}
