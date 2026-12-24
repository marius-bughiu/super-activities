using System.IO.Compression;
using System.Net.Sockets;
using System.Text.Json;

namespace Super.AppInsights.Activities.Tests;

internal static class LoopbackIngestion
{
    /// <summary>Whether an envelope is a custom event, a request, a dependency or an exception.</summary>
    internal static bool Is(string line, string kind)
    {
        using var envelope = JsonDocument.Parse(line);
        return envelope.RootElement.GetProperty("data").GetProperty("baseType").GetString() == kind;
    }

    internal static async Task<List<string>> ReceiveBatchesAsync(TcpListener listener, CancellationToken token, bool reject = false)
    {
        // The exporter may send some events in the background before the root flush.
        var payload = new List<string>();
        while (true)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(token); }
            // Windows can report a canceled accept as an aborted socket operation.
            catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or SocketException) { return payload; }
            using (client)
            {
                using var stream = client.GetStream();
                var body = await DeliveryTests.ReadPostAsync(stream, token);
                using var bytes = new MemoryStream(body);
                using var reader = new StreamReader(body is [0x1f, 0x8b, ..]
                    ? new GZipStream(bytes, CompressionMode.Decompress)
                    : bytes);
                while (reader.ReadLine() is { } line)
                    if (!string.IsNullOrWhiteSpace(line)) payload.Add(line);
                var response = reject
                    ? "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray()
                    : "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray();
                await stream.WriteAsync(response, token);
            }
        }
    }
}
