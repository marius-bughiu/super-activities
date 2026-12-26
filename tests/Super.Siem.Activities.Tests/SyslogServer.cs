using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Super.Extensions.Tests;

namespace Super.Siem.Activities.Tests;

/// <summary>What the receiver does with one connection.</summary>
internal enum SyslogFault { None, Reset, StopInTheMiddle, CloseTooEarly, CloseAtOnce, NeverClose }

/// <summary>A syslog receiver on this computer that reads until the sender ends the connection, as rsyslog and syslog-ng do.</summary>
internal sealed class SyslogServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly X509Certificate2 _authority = OutboundTestServer.CreateAuthority();
    private readonly X509Certificate2? _certificate;
    private readonly bool _requireClient;
    private readonly ConcurrentQueue<byte[]> _received = new();
    private int _connections;

    internal SyslogServer(bool tls = true, bool expired = false, bool wrongHost = false, bool requireClient = false)
    {
        _requireClient = requireClient;
        if (tls) _certificate = OutboundTestServer.Issue(_authority, OutboundTestServer.ServerAuth, expired, wrongHost ? IPAddress.Parse("127.0.0.2") : IPAddress.Loopback);
        Bundle = Path.GetTempFileName();
        File.WriteAllText(Bundle, _authority.ExportCertificatePem());
        _listener.Start();
        Address = $"{(tls ? "tls" : "tcp")}://{_listener.LocalEndpoint}";
        _ = Task.Run(async () =>
        {
            try { while (true) _ = HandleAsync(await _listener.AcceptTcpClientAsync()); }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException) { }
        });
    }

    internal string Address { get; }
    internal string Bundle { get; }
    internal int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    internal SslProtocols Protocols { get; init; } = SslProtocols.Tls12;
    internal ConcurrentQueue<SyslogFault> Faults { get; } = new();
    internal int Connections => Volatile.Read(ref _connections);
    internal X509Certificate2 IssueClient() => OutboundTestServer.Issue(_authority, OutboundTestServer.ClientAuth, expired: false, address: null);

    /// <summary>What arrived over each connection that the sender ended.</summary>
    internal byte[][] Received => [.. _received];

    /// <summary>The messages of all connections. A length before each message is the framing of RFC 5425.</summary>
    internal string[] Messages(bool counted = true) => [.. Received.SelectMany(bytes => counted ? [.. Counted(bytes)] : Lines(bytes))];

    private static List<string> Counted(byte[] bytes)
    {
        var messages = new List<string>();
        for (int start = 0; start < bytes.Length;)
        {
            int space = Array.IndexOf(bytes, (byte)' ', start), length = int.Parse(Encoding.ASCII.GetString(bytes, start, space - start), NumberStyles.None, CultureInfo.InvariantCulture);
            messages.Add(Encoding.UTF8.GetString(bytes, space + 1, length));
            start = space + 1 + length;
        }
        return messages;
    }

    private static string[] Lines(byte[] bytes)
    {
        string text = Encoding.UTF8.GetString(bytes);
        Xunit.Assert.EndsWith("\n", text);
        return text[..^1].Split('\n');
    }

    private async Task HandleAsync(TcpClient client)
    {
        using var connection = client;
        Interlocked.Increment(ref _connections);
        try
        {
            Faults.TryDequeue(out var fault);
            if (fault == SyslogFault.Reset)
            {
                Break(client);
                return;
            }
            if (fault == SyslogFault.CloseTooEarly) client.Client.Shutdown(SocketShutdown.Send);
            Stream stream = client.GetStream();
            if (_certificate != null) stream = await SecureAsync(stream);
            using var owned = stream;
            if (fault == SyslogFault.CloseAtOnce) return;
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            for (int read; (read = await stream.ReadAsync(buffer, _stop.Token)) > 0;)
            {
                bytes.Write(buffer, 0, read);
                if (fault == SyslogFault.StopInTheMiddle)
                {
                    Break(client);
                    return;
                }
            }
            // A sender that refuses the certificate ends the connection without a message.
            if (bytes.Length > 0) _received.Enqueue(bytes.ToArray());
            if (fault == SyslogFault.NeverClose) await Task.Delay(Timeout.Infinite, _stop.Token);
            if (stream is SslStream tls) await tls.ShutdownAsync();
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or AuthenticationException or OperationCanceledException) { }
    }

    // Reset the connection, as a system does for a process that ends with unread messages. TcpClient alone would first end its
    // side in order, and that can look like the end after the last message.
    private static void Break(TcpClient client)
    {
        client.LingerState = new(true, 0);
        client.Client.Close(0);
    }

    private async Task<SslStream> SecureAsync(Stream stream)
    {
        var tls = new SslStream(stream);
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = _certificate, EnabledSslProtocols = Protocols, ClientCertificateRequired = _requireClient, AllowTlsResume = false,
            RemoteCertificateValidationCallback = (_, certificate, _, _) => !_requireClient || certificate?.Issuer == _authority.Subject
        }, _stop.Token);
        return tls;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        _certificate?.Dispose();
        _authority.Dispose();
        File.Delete(Bundle);
    }
}
