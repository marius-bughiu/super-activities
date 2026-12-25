using Super.Shared;

namespace Super.Mcp.Activities;

/// <summary>The negotiated revision and, for a server with sessions over HTTP, the ID of the session that belongs to it.</summary>
internal sealed record McpLink(string Version, string? Session = null)
{
    internal bool IsModern => Version == McpRevision.Modern;
}

/// <summary>Carries messages to one server. It knows nothing about their meaning.</summary>
internal abstract class McpTransport
{
    private volatile McpLink? _link;

    /// <summary>What new requests use. Null until the server and the client agree. Replaced as a whole after a new handshake.</summary>
    internal McpLink? Link { get => _link; set => _link = value; }

    internal bool IsModern => Link?.IsModern == true;

    /// <summary>Sends a request and waits for its answer. Limits and timeouts come from the caller.</summary>
    internal abstract Task<McpReply> SendAsync(McpRequest request, CancellationToken cancellation);

    /// <summary>Sends a message that has no answer.</summary>
    internal abstract Task NotifyAsync(byte[] message, McpLink? link, CancellationToken cancellation);

    /// <summary>Whether a server learns from a message that nobody waits for a request any more.</summary>
    internal abstract bool AnnouncesCancellation { get; }

    /// <summary>Ends the connection and the server, if this client started it. Never throws.</summary>
    /// <param name="hurry">Whether a canceled job is waiting.</param>
    internal abstract Task CloseAsync(bool hurry);

    /// <summary>Ends a server that this client started without waiting for it.</summary>
    internal virtual void Kill() { }

    /// <summary>What a local server wrote about its own problems. Untrusted, and it can contain secrets.</summary>
    internal virtual ProgramErrors? Errors => null;
}
