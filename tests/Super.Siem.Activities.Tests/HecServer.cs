using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Super.Siem.Activities.Tests;

/// <summary>
/// A model of the Splunk HTTP Event Collector on a loopback port, written from the Splunk documentation: the
/// codes of "Possible error codes" and the acknowledgement channel. Answers that the documentation leaves open follow
/// the output of Splunk Enterprise 10.6.2 in https://github.com/ConduitIO/conduit-connector-http/pull/114. The
/// invalid-event-number counts from one for a refused index and from zero otherwise, and the events before that one
/// are kept. The model loses unindexed events and all channels when it stops. A real server can differ.
/// SplunkServerTests runs against one.
/// </summary>
internal sealed class HecServer : IDisposable
{
    internal const string Token = "11111111-2222-3333-4444-555555555555", AckToken = "66666666-7777-8888-9999-000000000000";

    internal sealed record Event(JsonObject Json, string Index)
    {
        internal string? Text(string name) => (string?)Json[name];
        internal string? Field(string name) => (string?)Json["fields"]?[name];
        internal string Id => Field("event_id")!;
    }

    internal sealed record Request(string Method, string Path, IReadOnlyDictionary<string, string> Headers, byte[] Sent)
    {
        internal long At { get; } = Environment.TickCount64;
        internal bool IsEvents => Path.EndsWith("/services/collector/event");
        internal byte[] Body => Headers.GetValueOrDefault("Content-Encoding") == "gzip" ? Unzip(Sent) : Sent;
    }

    private readonly object _gate = new();
    private readonly List<Event> _indexed = [];
    private readonly List<(string Channel, int Id, Event[] Events)> _memory = [];
    private readonly Dictionary<string, (int Next, HashSet<int> Ready)> _channels = [];
    private readonly List<Request> _requests = [];
    private readonly int _port;
    private TcpListener? _listener;

    /// <summary>Answers that come before the ordinary ones. An empty text closes the connection.</summary>
    internal ConcurrentQueue<string> Faults { get; } = new();
    internal bool TokenDisabled, AcksForgotten;
    /// <summary>The indexes that the token allows.</summary>
    internal HashSet<string> Indexes { get; } = ["main", "security"];
    /// <summary>The event_id of an event with invalid data.</summary>
    internal string? Damaged;
    /// <summary>While set, an answer that refuses an event has no acknowledgement for the ones before it.</summary>
    internal bool HideRefusedAcks;
    /// <summary>No event for this index is ever acknowledged.</summary>
    internal string? SilentIndex;
    /// <summary>While set, accepted events stay in memory.</summary>
    internal bool IndexingPaused;
    /// <summary>Called after each accepted request for events, before the answer.</summary>
    internal Action? OnAccepted;

    internal HecServer()
    {
        Start(0);
        _port = ((IPEndPoint)_listener!.LocalEndpoint).Port;
    }

    internal string Address => $"http://127.0.0.1:{_port}";
    internal Event[] Indexed { get { lock (_gate) return [.. _indexed]; } }
    internal Request[] Requests { get { lock (_gate) return [.. _requests]; } }
    internal Request[] Posts => [.. Requests.Where(request => request.IsEvents)];

    internal static string Answer(int status, string json = "", string headers = "") =>
        $"HTTP/1.1 {status} Reply\r\nContent-Type: application/json\r\nContent-Length: {json.Length}\r\nConnection: close\r\n{headers}\r\n{json}";

    /// <summary>Stop like a killed indexer. Whatever was not indexed is gone.</summary>
    internal void Stop()
    {
        lock (_gate)
        {
            _listener?.Stop();
            _listener = null;
            _memory.Clear();
            _channels.Clear();
        }
    }

    internal void Restart() => Start(_port);

    /// <summary>Start again without a broken connection, as behind a proxy that keeps accepting them.</summary>
    internal void Forget()
    {
        lock (_gate)
        {
            _memory.Clear();
            _channels.Clear();
        }
    }

    internal void ResumeIndexing()
    {
        lock (_gate)
        {
            IndexingPaused = false;
            foreach (var (channel, id, events) in _memory) Finish(channel, id, events);
            _memory.Clear();
        }
    }

    private void Finish(string channel, int id, Event[] events)
    {
        _indexed.AddRange(events);
        if (channel.Length > 0 && !AcksForgotten && events[0].Index != SilentIndex) _channels[channel].Ready.Add(id);
    }

    private void Start(int port)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        listener.Start();
        _listener = listener;
        _ = Task.Run(async () =>
        {
            try { while (true) _ = HandleAsync(await listener.AcceptTcpClientAsync()); }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException) { }
        });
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
                if (await stream.ReadAsync(next) == 0) return;
                head.Add(next[0]);
            }
            var lines = Encoding.ASCII.GetString([.. head]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            var headers = lines.Skip(1).Select(line => line.Split(": ", 2)).ToDictionary(pair => pair[0], pair => pair[1], StringComparer.OrdinalIgnoreCase);
            var body = new byte[int.Parse(headers.GetValueOrDefault("Content-Length", "0"))];
            await stream.ReadExactlyAsync(body);
            var start = lines[0].Split(' ');
            var request = new Request(start[0], start[1], headers, body);
            string answer;
            lock (_gate)
            {
                _requests.Add(request);
                answer = Faults.TryDequeue(out var fault) ? fault : Reply(request);
            }
            if (request.IsEvents && answer.StartsWith("HTTP/1.1 200")) OnAccepted?.Invoke();
            await stream.WriteAsync(Encoding.UTF8.GetBytes(answer));
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
    }

    private string Reply(Request request)
    {
        if (request.Method != "POST") return Answer(405);
        if (request.Path is not ("/services/collector/event" or "/services/collector/ack")) return Answer(404);
        if (request.Headers.GetValueOrDefault("Authorization") is not { } authorization) return Code(401, 2, "Token is required");
        if (!authorization.StartsWith("Splunk ")) return Code(401, 3, "Invalid authorization");
        string token = authorization[7..];
        if (token is not (Token or AckToken)) return Code(403, 4, "Invalid token");
        if (TokenDisabled) return Code(403, 1, "Token disabled");
        string? channel = request.Headers.GetValueOrDefault("X-Splunk-Request-Channel");
        if (token == AckToken && channel == null) return Code(400, 10, "Data channel is missing");
        if (channel != null && !Guid.TryParse(channel, out _)) return Code(400, 11, "Invalid data channel");
        return request.IsEvents ? Accept(request.Body, token == AckToken ? channel! : "") : Acknowledge(request.Body, token, channel);
    }

    private string Accept(byte[] body, string channel)
    {
        var events = new List<Event>();
        (int Code, string Text, int Event)? problem = null;
        foreach (var json in Objects(body))
        {
            string index = (string?)json["index"] ?? "main";
            problem = !json.ContainsKey("event") ? (12, "Event field is required", events.Count)
                : !Indexes.Contains(index) ? (7, "Incorrect index", events.Count + 1)
                : Damaged != null && (string?)json["fields"]?["event_id"] == Damaged ? (6, "Invalid data format", events.Count)
                : json["fields"] is JsonObject fields && fields.Any(field => field.Value is JsonObject) ? (15, "Error in handling indexed fields", events.Count) : null;
            if (problem != null) break;
            events.Add(new(json, index));
        }
        if (events.Count == 0 && problem == null) return Code(400, 5, "No data");
        int? id = null;
        if (channel.Length > 0 && events.Count > 0)
        {
            if (!_channels.TryGetValue(channel, out var state)) state = (0, []);
            id = state.Next;
            _channels[channel] = (state.Next + 1, state.Ready);
        }
        if (events.Count > 0 && IndexingPaused) _memory.Add((channel, id ?? 0, [.. events]));
        else if (events.Count > 0) Finish(channel, id ?? 0, [.. events]);
        // The events before an invalid one have an acknowledgement too.
        return problem is { } found ? Code(400, found.Code, found.Text, found.Event, HideRefusedAcks ? null : id) : Code(200, 0, "Success", ack: id);
    }

    private string Acknowledge(byte[] body, string token, string? channel)
    {
        if (token != AckToken) return Code(400, 14, "ACK is disabled");
        var ready = _channels.TryGetValue(channel!, out var state) ? state.Ready : [];
        // The status is deleted as soon as a client has seen that it is true.
        var acks = JsonNode.Parse(body)!["acks"]!.AsArray().Select(id => (int)id!).ToDictionary(id => id.ToString(), ready.Remove);
        return Answer(200, JsonSerializer.Serialize(new { acks }));
    }

    private static string Code(int status, int code, string text, int? bad = null, int? ack = null) => Answer(status, $$"""{"text":"{{text}}","code":{{code}}""" +
        (bad == null ? "" : $",\"invalid-event-number\":{bad}") + (ack == null ? "" : $",\"ackId\":{ack}") + "}");

    /// <summary>The JSON objects of a request, one after the other without an array around them.</summary>
    internal static List<JsonObject> Objects(byte[] body)
    {
        var result = new List<JsonObject>();
        for (int start = 0; start < body.Length;)
        {
            var reader = new Utf8JsonReader(body.AsSpan(start));
            if (body.AsSpan(start).Trim(" \r\n"u8).IsEmpty) break;
            result.Add(JsonNode.Parse(ref reader)!.AsObject());
            start += (int)reader.BytesConsumed;
        }
        return result;
    }

    private static byte[] Unzip(byte[] body)
    {
        using var result = new MemoryStream();
        using var gzip = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
        gzip.CopyTo(result);
        return result.ToArray();
    }

    public void Dispose() => Stop();
}
