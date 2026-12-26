using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Super.Extensions;
using Super.Shared;

namespace Super.CodingAgents.Activities;

/// <summary>One process of an agent from its start to its end, with its audit record.</summary>
internal sealed class AgentRun(CodingAgentSession session, AgentRequest request, string? traceParent, string? traceState)
{
    // Large enough for a tool result with a big file, which is one line.
    internal const int LineLimit = 16 * 1024 * 1024;
    internal const long OutputLimit = 256L * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false);
    // The last total of each kept session in this process. It grows by one entry for each session.
    private static readonly ConcurrentDictionary<string, decimal> SessionCosts = new(StringComparer.OrdinalIgnoreCase);

    private readonly Stopwatch _time = new();
    private volatile ChildProcess? _process;
    private volatile bool _killed;
    private ProgramErrors _errors = new("", false);

    internal AgentAnswer Answer { get; } = new();
    internal Exception? Failure { get; private set; }
    internal AiCall Record { get; } = new()
    {
        Operation = "invoke_agent", Agent = session.Cli.Name, Provider = session.Cli.Provider, Model = request.Model,
        Input = request.Prompt, WithoutPreviews = true
    };

    internal async Task RunAsync(CancellationToken cancellation)
    {
        _time.Start();
        try
        {
            await WorkAsync(cancellation).ConfigureAwait(false);
            Check();
            Close(AiCallOutcome.Completed);
        }
        catch (Exception error)
        {
            Close(error is OperationCanceledException or CodingAgentTimeoutException ? AiCallOutcome.Canceled : AiCallOutcome.Failed,
                error is CodingAgentFailedException failed ? failed.Code : error.GetType().FullName);
            // An error from a canceled step would abort the whole workflow.
            cancellation.ThrowIfCancellationRequested();
            Failure = error;
        }
    }

    /// <summary>
    /// Fills the record with everything that the agent has reported until now. Only the first call has an effect.
    /// </summary>
    internal void Close(AiCallOutcome outcome, string? errorType = null)
    {
        lock (Answer)
        {
            if (Record.Outcome != AiCallOutcome.Unspecified) return;
            (Record.Outcome, Record.ErrorType, Record.Duration) = (outcome, errorType, _time.Elapsed);
            Record.ResponseModel = Answer.Model;
            Record.ConversationId = Answer.SessionId;
            Record.Output = Answer.Structured ?? Answer.Text;
            (Record.InputTokens, Record.OutputTokens) = (Answer.InputTokens, Answer.OutputTokens);
            if (NewCosts() is { } cost) (Record.Cost, Record.CostCurrency) = (cost, "USD");
        }
    }

    /// <summary>The costs of this run alone, or null if they are unknown.</summary>
    private decimal? NewCosts()
    {
        if (Answer.CostUsd is not { } total) return null;
        // A continued session reports the costs of its earlier runs again. Those have their own records.
        decimal? earlier = request.Session == null ? 0 : SessionCosts.TryGetValue(request.Session, out var known) ? known : null;
        // Zero is a total too. Without it the next run would not know that nothing was spent before.
        if (request.KeepSession && Answer.SessionId is { } session) SessionCosts[session] = total;
        // A smaller total does not contain the earlier runs. Claude Code saves its total only at a normal end.
        return earlier > total ? total : total - earlier;
    }

    /// <summary>Ends the agent and everything it started at once, because the workflow is over.</summary>
    internal void Abort()
    {
        // The record is final before the kill, which would look like a failure of the agent.
        Close(AiCallOutcome.Canceled);
        _killed = true;
        _process?.Kill();
    }

    private async Task WorkAsync(CancellationToken cancellation)
    {
        DirectoryInfo? files = null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(session.Timeout);
        try
        {
            var schema = request.Schema;
            if (schema != null && session.Cli.SchemaFromFile)
            {
                files = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"super-coding-agent-{Guid.NewGuid():N}"));
                schema = Path.Combine(files.FullName, "schema.json");
                await File.WriteAllTextAsync(schema, request.Schema, Utf8, limit.Token).ConfigureAwait(false);
            }
            await TalkAsync(Start(session.Cli.Arguments(request, schema)), limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new CodingAgentTimeoutException($"{session.Cli.Name} did not finish within {session.Timeout}. It was stopped with every program " +
                "that it started. Files that it changed before stay changed.");
        }
        finally
        {
            try { files?.Delete(recursive: true); }
            // It has only the schema, and a virus scanner can hold it.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private ChildProcess Start(IReadOnlyList<string> arguments)
    {
        if (OperatingSystem.IsWindows()) AgentCli.CheckLength(session.File, arguments);
        try { return _process = ChildProcess.Start(session.File, arguments, session.Environment(traceParent, traceState), session.Folder); }
        // Its message is fixed text of this library.
        catch (ProgramStartException error) { throw new CodingAgentFailedException($"{session.Cli.Name} did not start. {error.Message}", "not_started"); }
    }

    private async Task TalkAsync(ChildProcess process, CancellationToken stop)
    {
        try
        {
            // The workflow can abort while the program starts.
            if (_killed) process.Kill();
            // Both at once. The agent can write a lot before it reads the whole prompt.
            _ = WriteAsync(process.Input);
            var reading = ReadAsync(process.Output);
            // A limit on the output ends the reader first, while the agent still runs.
            await (await Task.WhenAny(reading, process.Exited).WaitAsync(stop).ConfigureAwait(false)).ConfigureAwait(false);
            int code = await process.Exited.WaitAsync(stop).ConfigureAwait(false);
            // On macOS a forgotten child can hold the output open.
            try { await reading.WaitAsync(TimeSpan.FromSeconds(30), stop).ConfigureAwait(false); }
            catch (TimeoutException) { throw Failed("ended, but a program that it started kept its output open", "output_open"); }
            if (code != 0) Answer.ErrorCode ??= $"exit_code_{code}";
        }
        finally
        {
            // Nothing to do for a process that has ended. Every other way out must not leave one behind.
            if (!process.Exited.IsCompleted) process.Kill();
            await process.CloseAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            _errors = process.Errors;
        }
    }

    private async Task WriteAsync(Stream input)
    {
        try
        {
            await input.WriteAsync(Utf8.GetBytes(request.Prompt)).ConfigureAwait(false);
            await input.FlushAsync().ConfigureAwait(false);
            input.Close();
        }
        // The agent ended without reading everything. Its output says why.
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    private async Task ReadAsync(Stream output)
    {
        var lines = new LineReader(output, LineLimit);
        long total = 0;
        while (true)
        {
            ReadOnlyMemory<byte>? next;
            try { next = await lines.ReadAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (LineTooLongException) { throw TooMuch(); }
            if (next is not { } line) return;
            if ((total += line.Length + 1) > OutputLimit) throw TooMuch();
            if (line.Length == 0) continue;
            try
            {
                using var message = JsonDocument.Parse(line);
                lock (Answer) session.Cli.Read(message.RootElement, Answer);
            }
            // A launcher can write a note there. Without a result the run fails anyway.
            catch (JsonException) { }
        }
    }

    private CodingAgentFailedException TooMuch() => Failed("wrote more output than this step accepts", "output_too_large");

    private void Check()
    {
        if (Answer.ErrorCode is { } code) throw Failed(code switch
        {
            "error_max_turns" => "reached the limit of turns before it had an answer",
            "error_max_budget_usd" => "reached the limit of costs before it had an answer",
            _ => "ended with an error"
        }, code);
        if (!Answer.Finished) throw Failed("ended without a result", "no_result");
        if (request.Schema == null) return;
        // Claude Code reports the object apart from the text. The last message of Codex is the object.
        if (session.Cli.SchemaFromFile) Answer.Structured = IsJson(Answer.Text) ? Answer.Text : null;
        if (Answer.Structured == null)
            throw new CodingAgentOutputException($"{session.Cli.Name} finished without a structured output. It can have refused the request.");
    }

    private static bool IsJson(string? text)
    {
        try
        {
            using var document = JsonDocument.Parse(text ?? "");
            return true;
        }
        catch (JsonException) { return false; }
    }

    private CodingAgentFailedException Failed(string what, string code)
    {
        const int limit = 2000;
        // After a result, the error stream can only repeat a part of the work.
        bool stream = Answer is { Finished: false, ErrorText: null };
        // Short values too, because the list has nothing but credentials.
        var text = (stream ? _errors : new(Answer.ErrorText ?? "", false)).Without(session.Secrets, ValueRedaction.RedactedValue, shortest: 1).Trim();
        if (text.Length > limit) text = stream ? text[^limit..] : text[..limit];
        return new($"{session.Cli.Name} {what} ({code}). The AgentMessage property of this exception can say more.", code, text.Length == 0 ? null : text);
    }
}
