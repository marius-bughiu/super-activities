using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace Super.SecOps.Activities.Tests;

/// <summary>TLS on a free loopback port. It records what a client asks for and sends.</summary>
internal sealed class TlsServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<Stream, CancellationToken, Task> _answer;
    private readonly Task _serve;

    /// <summary>The certificate for the next connection, and the issuers that the server sends with it.</summary>
    internal X509Certificate2? Certificate { get; set; }
    internal X509Certificate2[] Issuers { get; init; } = [];

    /// <summary>One entry for each finished handshake: the requested name and the bytes that followed.</summary>
    internal List<(string Name, int Bytes)> Clients { get; } = [];
    internal TaskCompletionSource Connected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>The first connection has ended, also without a finished handshake.</summary>
    internal TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    internal string Source => $"127.0.0.1:{Port}";

    internal TlsServer(X509Certificate2 certificate) : this(null, certificate) { }

    /// <param name="answer">Replaces the handshake.</param>
    /// <param name="certificate">Certificate of the server.</param>
    internal TlsServer(Func<Stream, CancellationToken, Task>? answer, X509Certificate2? certificate = null)
    {
        Certificate = certificate;
        _answer = answer ?? HandshakeAsync;
        _listener.Start();
        _serve = ServeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _serve;
        _listener.Dispose();
        _stop.Dispose();
    }

    private async Task ServeAsync()
    {
        var clients = new List<Task>();
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                Connected.TrySetResult();
                clients.Add(AnswerAsync(client));
            }
        }
        catch (Exception error) when (_stop.IsCancellationRequested && error is OperationCanceledException or SocketException) { }
        await Task.WhenAll(clients);
    }

    private async Task AnswerAsync(TcpClient client)
    {
        using (client)
        {
            try { await _answer(client.GetStream(), _stop.Token); }
            // The client closes the connection as soon as it has the certificate.
            catch (Exception error) when (error is IOException or AuthenticationException or OperationCanceledException or SocketException) { }
        }
        Ended.TrySetResult();
    }

    private async Task HandshakeAsync(Stream stream, CancellationToken cancellation)
    {
        await using var tls = new SslStream(stream);
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificateContext = SslStreamCertificateContext.Create(Certificate!, [.. Issuers], offline: true)
        }, cancellation);
        int bytes = 0;
        var buffer = new byte[256];
        try
        {
            while (await tls.ReadAsync(buffer, cancellation) is > 0 and var count) bytes += count;
        }
        catch (IOException) { }
        lock (Clients) Clients.Add((tls.TargetHostName, bytes));
    }

    /// <summary>Waits until the server has seen the end of a number of connections.</summary>
    internal async Task<(string Name, int Bytes)[]> ClosedAsync(int count = 1)
    {
        for (int i = 0; i < 3000; i++)
        {
            lock (Clients)
            {
                if (Clients.Count >= count) return [.. Clients];
            }
            await Task.Delay(10);
        }
        throw new TimeoutException("The client did not close the connection.");
    }
}
