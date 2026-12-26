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

    private readonly Stopwatch _time = new();
    private volatile ChildProcess? _process;
    private volatile bool _killed;

    internal AgentAnswer Answer { get; } = new();
    internal Exception? Failure { get; private set; }
    /// <summary>The end of what a failed agent wrote to its error stream.</summary>
    internal ProgramErrors Errors { get; private set; }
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
            Record.Outcome = AiCallOutcome.Completed;
        }
        catch (Exception error)
        {
            Record.Outcome = error is OperationCanceledException or CodingAgentTimeoutException ? AiCallOutcome.Canceled : AiCallOutcome.Failed;
            Record.ErrorType = error is CodingAgentFailedException failed ? failed.Code : error.GetType().FullName;
            // An error from a canceled step would abort the whole workflow.
            cancellation.ThrowIfCancellationRequested();
            Failure = error;
        }
        finally
        {
            Record.Duration = _time.Elapsed;
            Record.ResponseModel = Answer.Model;
            Record.ConversationId = Answer.SessionId;
            Record.Output = Answer.Structured ?? Answer.Text;
            (Record.InputTokens, Record.OutputTokens) = (Answer.InputTokens, Answer.OutputTokens);
            // A continued session reports the costs of its earlier runs again. Those have their own records.
            if (request.Session == null && Answer.CostUsd is { } cost) (Record.Cost, Record.CostCurrency) = (cost, "USD");
        }
    }

    /// <summary>Ends the agent and everything it started at once.</summary>
    internal void Kill()
    {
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
            Errors = process.Errors;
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
                session.Cli.Read(message.RootElement, Answer);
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
        var text = Answer.ErrorText;
        return new($"{session.Cli.Name} {what} ({code}). The AgentMessage property of this exception and the log can say more.", code,
            text is { Length: > 2000 } ? text[..2000] : string.IsNullOrEmpty(text) ? null : text);
    }
}
