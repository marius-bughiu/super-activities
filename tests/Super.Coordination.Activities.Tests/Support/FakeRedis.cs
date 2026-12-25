using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Super.Coordination.Activities.Tests;

/// <summary>
/// Redis server on a local port for the real client library. It answers the handshake and has its own
/// version of the scripts of RedisStore. BackendTests run the scripts on a real server.
/// </summary>
internal sealed class FakeRedis : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    // A stopped listener reports port 0. The client would replace it with 6379, where a real server can run.
    private readonly EndPoint _address;
    private readonly List<TcpClient> _clients = [];
    private readonly HashSet<TcpClient> _forgotten = [];
    private readonly Dictionary<string, string> _scripts = [];
    private readonly Dictionary<string, Dictionary<string, long>> _keys = [];

    internal Records Records { get; init; } = new(Clock.System);

    internal FakeRedis()
    {
        _listener.Start();
        _address = _listener.LocalEndpoint;
        _ = AcceptAsync();
    }

    // Without SUBSCRIBE the client library opens one socket per connection. It opens the second one later,
    // so tests could not count connections. BackendTests use both.
    // The time limits are long, because a busy build machine can delay any answer by seconds.
    internal string Connection => $"{_address},connectTimeout=20000,asyncTimeout=20000,password=not-a-real-secret,$SUBSCRIBE=";

    /// <summary>Handles scripts but sends no answer, like a network that drops the packets from the server.</summary>
    internal bool Silent { get; set; }

    /// <summary>Error reply to every script.</summary>
    internal string? Error { get; set; }

    internal bool RejectPassword { get; set; }
    internal List<string> ClientNames { get; } = [];
    internal int Scripts { get; private set; }

    /// <summary>Number of connections so far.</summary>
    internal int Accepted { get; private set; }

    internal int Connected
    {
        get { lock (_clients) return _clients.Count; }
    }

    internal int Holders
    {
        get { lock (_keys) return _keys.Values.Sum(holders => holders.Count(holder => holder.Value > Now)); }
    }

    internal void Clear()
    {
        lock (_keys) _keys.Clear();
    }

    /// <summary>Ends every connection. Clients may connect again.</summary>
    internal void Drop()
    {
        lock (_clients)
        {
            foreach (var client in _clients) client.Dispose();
            _clients.Clear();
        }
    }

    /// <summary>Answers nothing on the present connections, like a firewall that forgot them. New ones work.</summary>
    internal void Forget()
    {
        lock (_clients) _forgotten.UnionWith(_clients);
    }

    public void Dispose()
    {
        _listener.Stop();
        Drop();
    }

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync();
                lock (_clients)
                {
                    _clients.Add(client);
                    Accepted++;
                }
                _ = Task.Run(() => ServeAsync(client));
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException) { }
    }

    private async Task ServeAsync(TcpClient client)
    {
        try
        {
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.Latin1);
            var (subscribed, silent) = (false, false);
            while (await reader.ReadLineAsync() is { } count)
            {
                var command = new string[int.Parse(count[1..])];
                for (var part = 0; part < command.Length; part++)
                {
                    var text = new char[int.Parse((await reader.ReadLineAsync())![1..])];
                    await reader.ReadBlockAsync(text);
                    await reader.ReadLineAsync();
                    command[part] = new(text);
                }
                subscribed |= command[0] == "SUBSCRIBE";
                lock (_clients)
                    if (_forgotten.Contains(client)) continue;
                var reply = Reply(command, subscribed);
                // The client matches answers by their order. After a lost one it would take the answer to its
                // own PING for that of the script.
                silent |= reply is null;
                if (!silent) await stream.WriteAsync(Encoding.Latin1.GetBytes(reply + "\r\n"));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        lock (_clients) _clients.Remove(client);
    }

    private string? Reply(string[] command, bool subscribed) => command switch
    {
        ["AUTH", ..] when RejectPassword => "-WRONGPASS invalid username-password pair or user is disabled.",
        _ when RejectPassword => "-NOAUTH Authentication required.",
        ["AUTH", ..] => "+OK",
        ["ECHO", var text] => Bulk(text),
        ["PING"] when subscribed => "*2\r\n" + Bulk("pong") + "\r\n" + Bulk(""),
        ["PING"] => "+PONG",
        ["SUBSCRIBE", var channel] => "*3\r\n" + Bulk("subscribe") + "\r\n" + Bulk(channel) + "\r\n:1",
        ["INFO", ..] => Bulk("redis_version:7.2.0\r\nredis_mode:standalone\r\nrole:master\r\n"),
        ["CLIENT", "SETNAME", var name] => Record(name),
        ["CONFIG", ..] => "*0",
        ["GET", ..] => "$-1",
        ["SCRIPT", "LOAD", var script] => Bulk(Load(script)),
        ["EVALSHA", var hash, "1", ..] => Run(_scripts[hash], command[3..]),
        ["EVAL", var script, "1", ..] => Run(script, command[3..]),
        _ => "-ERR unknown command"
    };

    private static string Bulk(string text) => $"${text.Length}\r\n{text}";

    private string Record(string name)
    {
        lock (ClientNames) ClientNames.Add(name);
        return "+OK";
    }

    private string Load(string script)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.Latin1.GetBytes(script))).ToLowerInvariant();
        lock (_scripts) _scripts[hash] = script;
        return hash;
    }

    private string? Run(string script, string[] values)
    {
        lock (_keys)
        {
            Scripts++;
            if (Error is not null) return "-" + Error;
            if (RedisStore.Statements.FirstOrDefault(one => one.Value == script) is { Value: not null } statement)
            {
                var (state, outputs) = Records.Ask(new(statement.Key, values[0], values[1],
                    TimeSpan.FromMilliseconds(long.Parse(values[2])), values[3].Length == 0 ? null : values[3],
                    TimeSpan.FromMilliseconds(long.Parse(values[4])), values[5]));
                return Silent ? null : Bulk($"{(int)state}{outputs}");
            }
            var (key, holder) = (values[0], values[1]);
            if (!_keys.TryGetValue(key, out var holders)) _keys.Add(key, holders = []);
            var done = script.Contains("ZCARD") ? holders.Count(one => one.Value > Now) < int.Parse(values[3])
                : script.Contains("ZSCORE") ? holders.GetValueOrDefault(holder) > Now
                : holders.Remove(holder);
            if (done && values.Length > 2) holders[holder] = Now + long.Parse(values[2]);
            return Silent ? null : done ? ":1" : ":0";
        }
    }
}
