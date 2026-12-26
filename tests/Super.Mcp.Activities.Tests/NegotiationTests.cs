using System.Text.Json;
using Xunit;

namespace Super.Mcp.Activities.Tests;

/// <summary>Which revision a server gets that answers late, not at all or in another order.</summary>
public sealed class NegotiationTests
{
    private const string Discovered = """{"supportedVersions":["2026-07-28"]}""", Started = """{"protocolVersion":"2025-11-25"}""";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(6);

    /// <summary>A result or an error code, a number of milliseconds after the program started to read. Without both there is no answer.</summary>
    private sealed record Late(int After, string? Result = null, int Error = 0, bool Broken = false);

    /// <summary>A server that reads nothing until it has started.</summary>
    /// <param name="start">Milliseconds until it starts. Without a number it starts when the client has sent the handshake.</param>
    private sealed class Script(int? start, Late discover, Late ping, Late initialize) : McpTransport
    {
        private readonly Task? _started = start is { } time ? Task.Delay(time) : null;
        private readonly TaskCompletionSource _handshake = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal List<string> Sent { get; } = [];
        internal override bool AnnouncesCancellation => true;

        internal override async Task<McpReply> SendAsync(McpRequest request, CancellationToken cancellation)
        {
            lock (Sent) Sent.Add(request.Method);
            var answer = request.Method switch { "initialize" => initialize, "ping" => ping, _ => discover };
            if (request.Method == "initialize") _handshake.TrySetResult();
            await (_started ?? _handshake.Task).WaitAsync(cancellation);
            await Task.Delay(answer.Result == null && answer.Error == 0 && !answer.Broken ? Timeout.Infinite : answer.After, cancellation);
            if (answer.Broken) throw new McpConnectionException("Broken");
            return answer.Result != null ? new(JsonDocument.Parse(answer.Result).RootElement) : new(Error: new(answer.Error, null, null));
        }

        internal override Task NotifyAsync(byte[] message, McpLink? link, CancellationToken cancellation)
        {
            lock (Sent) Sent.Add("initialized");
            return Task.CompletedTask;
        }

        internal override Task CloseAsync(bool hurry) => Task.CompletedTask;
    }

    private static readonly Late Silent = new(0), Empty = new(0, "{}"), Unknown = new(0, Error: McpCode.MethodNotFound);

    private static async Task<string> Connect(Script server, McpProtocolVersion pin = McpProtocolVersion.Automatic)
    {
        await new McpSession(server, pin, Limit).ConnectAsync(Limit, CancellationToken.None);
        return server.Link!.Version;
    }

    [Fact]
    public async Task AServerThatStartsLateGetsNoHandshake()
    {
        // The answer to the ping overtakes the one to the question.
        var server = new Script(3400, new(150, Discovered), Empty, new(0, Started));
        Assert.Equal(Server.Modern, await Connect(server));
        Assert.Equal(["server/discover", "ping"], server.Sent);
    }

    [Fact]
    public async Task AnAwakeServerThatIgnoresTheQuestionGetsTheHandshake()
    {
        var time = System.Diagnostics.Stopwatch.StartNew();
        var server = new Script(0, Silent, Empty, new(0, Started));
        Assert.Equal(Server.Legacy, await Connect(server));
        Assert.Equal(["server/discover", "ping", "initialize", "initialized"], server.Sent);
        // It does not wait for the time that a silent program has.
        Assert.True(time.Elapsed < Limit * 0.75, time.Elapsed.ToString());
    }

    [Fact]
    public async Task AServerThatIgnoresThePingTooGetsTheHandshake() =>
        Assert.Equal(Server.Legacy, await Connect(new Script(0, Silent, Silent, new(0, Started))));

    [Fact]
    public async Task AServerThatRefusesTheHandshakeKeepsTheNewProtocol()
    {
        // It starts when everything is already sent. -32022 is a code of the new protocol, so the other answer must come.
        var server = new Script(null, new(600, Discovered), Unknown, new(0, Error: McpCode.UnsupportedVersion));
        Assert.Equal(Server.Modern, await Connect(server));
        Assert.Equal(["server/discover", "ping", "initialize"], server.Sent);
    }

    [Fact]
    public async Task AnAcceptedHandshakeDecidesAlsoWhenTheQuestionHasAnAnswer()
    {
        var server = new Script(null, new(0, Discovered), Empty, new(100, Started));
        Assert.Equal(Server.Legacy, await Connect(server));
        Assert.Equal("initialized", server.Sent[^1]);
    }

    [Fact]
    public async Task ARefusedHandshakeWithoutAnotherAnswerIsReported() =>
        Assert.Contains("-32603", (await Assert.ThrowsAsync<McpConnectionException>(() => Connect(new Script(0, Silent, Empty, new(0, Error: -32603))))).Message);

    [Fact]
    public async Task AQuestionThatFailsLateDoesNotEndTheHandshake() =>
        Assert.Equal(Server.Legacy, await Connect(new Script(null, new(0, Broken: true), Empty, new(200, Started))));

    [Fact]
    public async Task AFailedQuestionIsNoReasonForAHandshake()
    {
        var server = new Script(0, new(0, Broken: true), Empty, new(0, Started));
        await Assert.ThrowsAsync<McpConnectionException>(() => Connect(server));
        Assert.Equal(["server/discover"], server.Sent);
    }

    [Fact]
    public async Task APinnedRevisionHasTheWholeTime()
    {
        Assert.Equal(Server.Modern, await Connect(new Script(3600, new(0, Discovered), Silent, Silent), McpProtocolVersion.V2026_07_28));
        // Silence says nothing about the revisions of a server.
        var silent = new Script(0, Silent, Silent, Silent);
        Assert.Contains("within 6 s", (await Assert.ThrowsAsync<McpTimeoutException>(() => Connect(silent, McpProtocolVersion.V2026_07_28))).Message);
        Assert.Equal(["server/discover"], silent.Sent);
    }
}
