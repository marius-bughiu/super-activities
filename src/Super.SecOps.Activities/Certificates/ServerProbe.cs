using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace Super.SecOps.Activities;

/// <summary>Opens one TLS connection to read the certificate of a server. It sends nothing after the handshake.</summary>
internal static class ServerProbe
{
    /// <param name="host">Name or address to connect to.</param>
    /// <param name="port">TCP port.</param>
    /// <param name="serverName">Name for SNI and for the comparison with the certificate.</param>
    /// <param name="timeout">Time for the whole check.</param>
    /// <param name="roots">Returns the roots to trust instead of those of the system. Only tests set it.</param>
    /// <param name="cancellation">Stops the check when the workflow is canceled.</param>
    internal static async Task<CertificateInfo> ReadAsync(string host, int port, string serverName, TimeSpan timeout,
        Func<X509Certificate2Collection>? roots, CancellationToken cancellation)
    {
        string source = host.Contains(':') ? $"[{host}]:{port}" : $"{host}:{port}";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(timeout);
        var stop = limit.Token;
        CertificateInfo? info = null;
        using var client = new TcpClient();
        // Not every system can stop a name lookup. None can stop the check of the certificate, in which macOS and .NET 6
        // can download an issuer. The step then ends without it and closes the connection.
        var reading = Task.Run(HandshakeAsync, stop);
        // An error that comes later has no other reader.
        _ = reading.ContinueWith(static late => late.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        try { return await reading.WaitAsync(stop).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new TimeoutException($"{source} did not complete a TLS handshake within {timeout.TotalSeconds:0.###} seconds.");
        }
        catch (Exception error) when (error is SocketException or IOException or AuthenticationException && !cancellation.IsCancellationRequested)
        {
            throw new IOException($"The certificate of {source} could not be read. {error.Message}", error);
        }

        async Task<CertificateInfo> HandshakeAsync()
        {
            await client.ConnectAsync(host, port, stop).ConfigureAwait(false);
            await using var tls = new SslStream(client.GetStream());
            await tls.AuthenticateAsClientAsync(CreateOptions(), stop).ConfigureAwait(false);
            return info! with { Protocol = tls.SslProtocol.ToString(), CipherSuite = tls.NegotiatedCipherSuite.ToString() };
        }

        SslClientAuthenticationOptions CreateOptions()
        {
            var options = new SslClientAuthenticationOptions
            {
                TargetHost = serverName,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                // Accepts every certificate, because the connection only reads it and carries no data.
                // The handshake must still succeed, so the server has proved that it has the private key.
                RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
                {
                    // Without a certificate the handshake fails, and so does the step.
                    if (certificate is null) return false;
                    using var copy = new X509Certificate2(certificate);
                    info = CertificateReader.Read(copy, source, DateTime.UtcNow, chain?.ChainPolicy.ExtraStore ?? new(), roots?.Invoke(),
                        errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) ? CertificateProblems.WrongName : CertificateProblems.None);
                    return true;
                }
            };
            // .NET 8 has these properties and .NET 6 does not. A resumed session could return an old certificate, and
            // the default chain policy could open a URL that the certificate names.
            Set("AllowTlsResume", false);
            Set("CertificateChainPolicy", CertificateReader.OfflinePolicy());
            return options;

            void Set(string name, object value) => typeof(SslClientAuthenticationOptions).GetProperty(name)?.SetValue(options, value);
        }
    }
}
