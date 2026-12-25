using Super.Shared;

namespace Super.Mcp.Activities;

/// <summary>An open server and what the project allows with it. The activities in a scope find it by its name.</summary>
internal sealed class McpConnection(McpTarget target, McpPolicy policy, Func<McpTransport> open, Func<McpTransport, McpSession> start)
{
    internal const string Property = "Super.Mcp.Connection";
    private volatile McpTransport? _transport;
    private volatile bool _killed;

    internal McpTarget Target => target;
    internal McpPolicy Policy => policy;
    internal McpSession Session { get; private set; } = null!;

    /// <summary>Thrown after the server ended. The first failure wins, so the body's own exception is never replaced.</summary>
    internal Exception? Failure { get; set; }
    internal bool Connected { get; private set; }
    internal bool Closing { get; set; }
    internal bool Hurry { get; set; }

    /// <summary>What the server wrote before it answered for the first time. No call was sent yet that it could repeat.</summary>
    internal ProgramErrors? StartErrors { get; private set; }

    internal async Task OpenAsync(TimeSpan limit, CancellationToken cancellation)
    {
        try
        {
            // Reading files and starting a program can block, so none of it runs on the workflow thread.
            _transport = open();
            // The workflow can abort while the program starts.
            if (_killed) _transport.Kill();
            Session = start(_transport);
            await Session.ConnectAsync(limit, cancellation).ConfigureAwait(false);
            Connected = true;
        }
        catch (Exception error)
        {
            // An error from a canceled step would abort the whole workflow.
            cancellation.ThrowIfCancellationRequested();
            Failure = error;
        }
    }

    internal async Task CloseAsync()
    {
        if (_transport is not { } transport) return;
        await transport.CloseAsync(Hurry).ConfigureAwait(false);
        if (!Connected) StartErrors = transport.Errors;
    }

    /// <summary>Ends a local server at once.</summary>
    internal void Kill()
    {
        _killed = true;
        _transport?.Kill();
    }
}
