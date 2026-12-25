using System.Collections.Concurrent;
using Super.Extensions;
using Super.Shared;

namespace Super.Mcp.Activities;

/// <summary>Messages as lines on the standard input and output of a server that this client starts.</summary>
internal sealed class StdioTransport : McpTransport
{
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(2);
    private readonly ChildProcess _server;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<McpReply>> _waiting = new();
    private readonly SemaphoreSlim _writing = new(1, 1);
    private volatile McpConnectionException? _ended;
    private int _noise;

    internal StdioTransport(ChildProcess server)
    {
        _server = server;
        _ = Task.Run(ReadAsync);
    }

    internal override bool AnnouncesCancellation => true;
    internal override ProgramErrors? Errors => _server.Errors;
    internal int Id => _server.Id;

    internal override async Task<McpReply> SendAsync(McpRequest request, CancellationToken cancellation)
    {
        var answer = new TaskCompletionSource<McpReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[request.Id] = answer;
        try
        {
            // The server can end at any moment. Look only after this request is in the list that its end empties.
            if (_ended is { } ended) throw ended;
            await PostAsync(request.Serialize(), cancellation).ConfigureAwait(false);
            return await answer.Task.WaitAsync(cancellation).ConfigureAwait(false);
        }
        finally { _waiting.TryRemove(request.Id, out _); }
    }

    internal override Task NotifyAsync(byte[] message, McpLink? link, CancellationToken cancellation) => PostAsync(message, cancellation);

    private async Task PostAsync(byte[] message, CancellationToken cancellation)
    {
        await _writing.WaitAsync(cancellation).ConfigureAwait(false);
        // Half a message would spoil the next one. A canceled caller leaves, and the write goes on without it.
        await WriteAsync(message).WaitAsync(cancellation).ConfigureAwait(false);
    }

    private async Task WriteAsync(byte[] message)
    {
        try
        {
            var line = new byte[message.Length + 1];
            message.CopyTo(line, 0);
            line[^1] = (byte)'\n';
            await _server.Input.WriteAsync(line).ConfigureAwait(false);
            await _server.Input.FlushAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
            throw _ended ?? new McpConnectionException("The MCP server does not accept messages any more.");
        }
        finally { _writing.Release(); }
    }

    private async Task ReadAsync()
    {
        McpConnectionException end;
        try
        {
            var lines = new LineReader(_server.Output, McpLimits.MessageBytes);
            while (await lines.ReadAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
            {
                if (line.IsEmpty) continue;
                // Only messages belong here, but some servers greet with a line of text. It cannot pass for an answer.
                if (McpMessage.TryParse(line) is not { } message) _noise++;
                else if (message.IsRequest)
                {
                    if (!IsModern) await PostAsync(message.Refusal(), CancellationToken.None).ConfigureAwait(false);
                }
                else if (message.Id is { } id && _waiting.TryGetValue(id, out var waiting) && message.Answers(id))
                {
                    if (message.Reply is { } reply) waiting.TrySetResult(reply);
                    else waiting.TrySetException(new McpConnectionException("The MCP server sent an invalid answer."));
                }
            }
            end = await EndAsync().ConfigureAwait(false);
        }
        catch (LineTooLongException) { end = new($"The MCP server sent a message above {McpLimits.MessageBytes / 1024 / 1024} MiB."); }
        catch (Exception error) when (!ExceptionGuard.IsFatal(error))
        {
            end = await EndAsync().ConfigureAwait(false);
        }
        _ended = end;
        foreach (var waiting in _waiting.Values) waiting.TrySetException(end);
    }

    private async Task<McpConnectionException> EndAsync()
    {
        bool ended = await Task.WhenAny(_server.Exited, Task.Delay(Grace)).ConfigureAwait(false) == _server.Exited;
        return new((ended ? $"The MCP server ended with exit code {await _server.Exited.ConfigureAwait(false)}."
            : "The MCP server closed its output.") + (_noise > 0
            ? $" It wrote {_noise} lines to its standard output that are not MCP messages." : ""));
    }

    internal override Task CloseAsync(bool hurry) => _server.CloseAsync(hurry ? TimeSpan.FromMilliseconds(200) : Grace);

    internal override void Kill() => _server.Kill();
}
