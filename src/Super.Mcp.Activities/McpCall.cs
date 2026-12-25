using System.Diagnostics;
using System.Text.Json;
using Super.Extensions;

namespace Super.Mcp.Activities;

/// <summary>One use of a server by an activity, with its audit record.</summary>
/// <param name="method">Method of the protocol, such as tools/call.</param>
/// <param name="send">Sends the request. The answer is one result, or the entries of a list.</param>
internal sealed class McpCall(string method, Func<TraceContext?, CancellationToken, Task<IReadOnlyList<JsonElement>>> send)
{
    private readonly Stopwatch _time = new();

    /// <summary>Tool that the allow-list must name. Null for everything that only needs an allowed server.</summary>
    internal string? Tool { get; init; }

    /// <summary>What was asked for, in a form that an auditor can write again. Records contain only its keyed hash.</summary>
    internal string? Input { get; init; }

    internal string Method => method;
    internal IReadOnlyList<JsonElement>? Results { get; private set; }
    internal JsonElement Result => Results![0];
    internal Exception? Failure { get; private set; }
    internal AiCall Record { get; private set; } = null!;

    internal void Describe(string server) => Record = new()
    {
        // The OpenTelemetry conventions name an operation only for tools.
        Operation = Tool == null ? null : "execute_tool",
        Tool = Tool, McpMethod = method, Server = server, Input = Input, WithoutPreviews = true
    };

    internal async Task RunAsync(TraceContext? trace, CancellationToken cancellation)
    {
        _time.Start();
        try
        {
            Results = await send(trace, cancellation).ConfigureAwait(false);
            Record.Outcome = AiCallOutcome.Completed;
        }
        catch (Exception error)
        {
            Record.Outcome = error is OperationCanceledException or McpTimeoutException ? AiCallOutcome.Canceled : AiCallOutcome.Failed;
            Record.ErrorType = error is McpRequestException refused
                ? refused.Code.ToString(System.Globalization.CultureInfo.InvariantCulture) : error.GetType().FullName;
            // An error from a canceled step would abort the whole workflow.
            cancellation.ThrowIfCancellationRequested();
            Failure = error;
        }
        finally { Record.Duration = _time.Elapsed; }
    }
}
