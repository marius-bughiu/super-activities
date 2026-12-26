using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Super.Cli.Tests.Trace;

/// <summary>A server on the loopback address that answers with fixed text and remembers every request.</summary>
internal sealed class TraceServer : IDisposable
{
    internal sealed record Request(string Method, string Path, string Query, string? Authorization, string? Tenant);

    private readonly HttpListener _listener = new();
    private readonly Func<Request, string?> _reply;
    /// <summary>The status of an answer without JSON.</summary>
    internal Func<Request, int> Status { get; init; } = _ => 404;

    internal string Address { get; }
    internal List<Request> Requests { get; } = [];

    /// <param name="reply">Returns JSON, or null for Status.</param>
    internal TraceServer(Func<Request, string?> reply)
    {
        _reply = reply;
        using (var port = new TcpListener(IPAddress.Loopback, 0))
        {
            port.Start();
            // Windows lets every user listen on this name.
            Address = $"http://localhost:{((IPEndPoint)port.LocalEndpoint).Port}/";
        }
        _listener.Prefixes.Add(Address);
        _listener.Start();
        _ = ServeAsync();
    }

    public void Dispose() => _listener.Close();

    private async Task ServeAsync()
    {
        while (true)
        {
            try
            {
                var context = await _listener.GetContextAsync();
                var url = context.Request.Url!;
                var request = new Request(context.Request.HttpMethod, url.AbsolutePath, Uri.UnescapeDataString(url.Query),
                    context.Request.Headers["Authorization"], context.Request.Headers["X-Scope-OrgID"]);
                Requests.Add(request);
                string? body = _reply(request);
                if (body == null) context.Response.StatusCode = Status(request);
                context.Response.ContentType = "application/json";
                context.Response.Close(Encoding.UTF8.GetBytes(body ?? "{}"), willBlock: true);
            }
            catch (Exception error) when (error is HttpListenerException or ObjectDisposedException or IOException)
            {
                if (!_listener.IsListening) return;
            }
        }
    }
}
