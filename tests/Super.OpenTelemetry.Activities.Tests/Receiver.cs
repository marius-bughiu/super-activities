using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Super.OpenTelemetry.Activities.Tests;

/// <summary>An HTTP server on a loopback port that records OTLP requests and answers from a script.</summary>
internal sealed class Receiver : IDisposable
{
    internal sealed record Request(string Method, string Path, IReadOnlyDictionary<string, string> Headers, byte[] Sent)
    {
        internal DateTime At { get; } = DateTime.UtcNow;
        internal byte[] Body => Headers.GetValueOrDefault("Content-Encoding") == "gzip" ? Unzip(Sent) : Sent;
    }

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Request> _requests = [];
    private readonly Task _serve;

    /// <summary>Raw bytes to send, and whether to keep the connection open after them.</summary>
    internal sealed record Response(byte[] Bytes, bool Hold = false);

    internal static readonly Response Silence = new([], Hold: true), Hangup = new([]);

    /// <summary>The response for the request with this index.</summary>
    internal Func<int, Response> Answer { get; set; } = static _ => Reply(200);

    internal Receiver()
    {
        _listener.Start();
        _serve = ServeAsync();
    }

    internal string Address => $"http://{_listener.LocalEndpoint}";

    internal Request[] Requests
    {
        get { lock (_requests) return _requests.ToArray(); }
    }

    internal ReceivedSpan[] Spans => Requests.Where(static request => request.Method == "POST" && !IsMetrics(request) && !IsLogs(request))
        .SelectMany(static request => ReceivedSpan.Read(request.Body)).ToArray();

    internal ReceivedPoint[] Points => Requests.Where(IsMetrics).SelectMany(static request => ReceivedPoint.Read(request.Body)).ToArray();

    internal ReceivedLog[] Logs => Requests.Where(IsLogs).SelectMany(static request => ReceivedLog.Read(request.Body)).ToArray();

    internal static bool IsLogs(Request request) => request.Path.EndsWith("/v1/logs", StringComparison.Ordinal);

    internal static bool IsMetrics(Request request) => request.Path.EndsWith("/v1/metrics", StringComparison.Ordinal);

    internal static Response Reply(int status, byte[]? body = null, string headers = "") =>
        new([.. Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Reply\r\nContent-Type: application/x-protobuf\r\n" +
            $"Content-Length: {body?.Length ?? 0}\r\nConnection: close\r\n{headers}\r\n"), .. body ?? []]);

    /// <summary>The address of a collector that has just stopped.</summary>
    internal static string Closed()
    {
        using var stopped = new Receiver();
        return stopped.Address;
    }

    private async Task ServeAsync()
    {
        var clients = new List<Task>();
        try
        {
            while (true) clients.Add(HandleAsync(await _listener.AcceptTcpClientAsync(_stop.Token)));
        }
        // Windows can report a canceled accept as an aborted socket operation.
        catch (Exception ex) when (_stop.IsCancellationRequested && ex is OperationCanceledException or SocketException) { }
        await Task.WhenAll(clients);
    }

    private async Task HandleAsync(TcpClient client)
    {
        using var connection = client;
        try
        {
            var stream = client.GetStream();
            var head = new List<byte>();
            var next = new byte[1];
            while (head.Count < 4 || !head.TakeLast(4).SequenceEqual("\r\n\r\n"u8.ToArray()))
            {
                await stream.ReadExactlyAsync(next, _stop.Token);
                head.Add(next[0]);
            }
            var lines = Encoding.Latin1.GetString(head.ToArray()).TrimEnd().Split("\r\n");
            var headers = lines.Skip(1).Select(static line => line.Split(": ", 2))
                .ToDictionary(static line => line[0], static line => line[1], StringComparer.OrdinalIgnoreCase);
            var body = new byte[int.Parse(headers.GetValueOrDefault("Content-Length", "0"))];
            await stream.ReadExactlyAsync(body, _stop.Token);
            var first = lines[0].Split(' ');
            int index;
            lock (_requests)
            {
                index = _requests.Count;
                _requests.Add(new(first[0], first[1], headers, body));
            }
            var answer = Answer(index);
            await stream.WriteAsync(answer.Bytes, _stop.Token);
            // Ends when the client gives up or the test does.
            if (answer.Hold) await stream.ReadExactlyAsync(next, _stop.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
    }

    private static byte[] Unzip(byte[] body)
    {
        using var result = new MemoryStream();
        using (var gzip = new GZipStream(new MemoryStream(body), CompressionMode.Decompress)) gzip.CopyTo(result);
        return result.ToArray();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _serve.GetAwaiter().GetResult();
        _listener.Stop();
        _stop.Dispose();
    }
}
