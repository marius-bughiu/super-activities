using System.Activities;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Super.Extensions;
using Super.Shared;

namespace Super.CodingAgents.Activities;

/// <summary>
/// Gives one prompt to the agent of the <see cref="CodingAgentScope"/> around it and waits for the answer. Each run
/// writes one audit record.
/// </summary>
[DisplayName(Name)]
[Description("Gives a prompt to a coding agent and returns its answer, its usage and its session.")]
public sealed class RunCodingAgent : NativeActivity, ISuppressArgumentCapture
{
    private const string Name = "Run Coding Agent";
    internal const int PromptLimit = 1_000_000, SchemaLimit = 20_000;
    internal const string PromptDescription = "What the agent has to do, up to 1,000,000 characters. The agent also acts on instructions in texts that you add.";
    internal const string ModelDescription = "Model, by the name that the agent knows. Blank uses the default of the agent.";
    internal const string OutputSchemaDescription = "JSON Schema of the answer, up to 20,000 characters. The step then fails if there is no such answer.";
    internal const string ContinueSessionDescription = "Session ID of an earlier run whose conversation goes on. That run needs Keep sessions in its scope.";
    internal const string TextDescription = "Last message of the agent. Do not trust it like your own text.";
    internal const string StructuredOutputDescription = "The answer as JSON. Only with an output schema.";
    internal const string SessionIdDescription = "ID of the conversation, for Continue session.";
    internal const string InputTokensDescription = "Input tokens that the agent reports, with cached ones. 0 if it reports none.";
    internal const string OutputTokensDescription = "Output tokens that the agent reports. 0 if it reports none.";
    internal const string CostUsdDescription = "Costs in US dollars as Claude Code estimates them. A continued session includes its earlier runs. Codex reports none, so it is 0.";
    internal const string DeniedToolsDescription = "Names of the tools that the agent wanted to use and could not.";

    private static readonly Regex ModelName = new(@"\A[A-Za-z0-9][A-Za-z0-9._:/@\[\]-]{0,199}\z", RegexOptions.CultureInvariant);
    private readonly Variable<AgentRun?> _run = new();
    private readonly ActivityAction<Func<CancellationToken, Task>> _step = AsyncStep.Create();

    /// <summary>Creates a Run Coding Agent activity.</summary>
    public RunCodingAgent() => DisplayName = Name;

    /// <summary>What the agent has to do.</summary>
    [RequiredArgument]
    [Description(PromptDescription)]
    public InArgument<string> Prompt { get; set; } = new();

    /// <summary>Model, by the name that the agent knows.</summary>
    [Description(ModelDescription)]
    public InArgument<string>? Model { get; set; } = new();

    /// <summary>JSON Schema of the answer.</summary>
    [Description(OutputSchemaDescription)]
    public InArgument<string>? OutputSchema { get; set; } = new();

    /// <summary>Session ID of an earlier run whose conversation goes on.</summary>
    [Description(ContinueSessionDescription)]
    public InArgument<string>? ContinueSession { get; set; } = new();

    /// <summary>Last message of the agent.</summary>
    [Description(TextDescription)]
    public OutArgument<string>? Text { get; set; }

    /// <summary>The answer as JSON.</summary>
    [Description(StructuredOutputDescription)]
    public OutArgument<string>? StructuredOutput { get; set; }

    /// <summary>ID of the conversation.</summary>
    [Description(SessionIdDescription)]
    public OutArgument<string>? SessionId { get; set; }

    /// <summary>Input tokens that the agent reports.</summary>
    [Description(InputTokensDescription)]
    public OutArgument<long>? InputTokens { get; set; }

    /// <summary>Output tokens that the agent reports.</summary>
    [Description(OutputTokensDescription)]
    public OutArgument<long>? OutputTokens { get; set; }

    /// <summary>Costs in US dollars as the agent estimates them.</summary>
    [Description(CostUsdDescription)]
    public OutArgument<decimal>? CostUsd { get; set; }

    /// <summary>Names of the tools that the agent could not use.</summary>
    [Description(DeniedToolsDescription)]
    public OutArgument<string[]>? DeniedTools { get; set; }

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        SuperExtensions.RegisterConfiguration(metadata);
        metadata.AddImplementationVariable(_run);
        metadata.AddImplementationDelegate(_step);
    }

    /// <inheritdoc />
    protected override void Execute(NativeActivityContext context)
    {
        var session = Session(context);
        var request = Prepare(context, session);
        var trace = SuperExtensions.TryDispatcherFor(context) is { Initialized: true } dispatcher
            ? dispatcher.TraceContextFor(context.WorkflowInstanceId) : null;
        var run = new AgentRun(session, request, trace?.TraceParent, trace?.TraceState);
        try { SuperExtensions.EnsureAiBudget(context); }
        catch (AiBudgetExceededException error)
        {
            (run.Record.Outcome, run.Record.ErrorType) = (AiCallOutcome.Blocked, error.GetType().FullName);
            SuperExtensions.TryRecordAiCall(context, this, run.Record);
            throw;
        }
        _run.Set(context, run);
        context.ScheduleAction(_step, cancellation => run.RunAsync(cancellation), OnDone);
    }

    private CodingAgentSession Session(NativeActivityContext context) => context.Properties.Find(CodingAgentSession.Property) as CodingAgentSession ??
        throw new CodingAgentException($"'{DisplayName}' needs a Coding Agent Scope around it.");

    private AgentRequest Prepare(NativeActivityContext context, CodingAgentSession session)
    {
        var prompt = Prompt.Get(context);
        if (string.IsNullOrWhiteSpace(prompt) || prompt.Length > PromptLimit)
            throw new CodingAgentException($"'{DisplayName}' needs a prompt with up to 1,000,000 characters.");
        var model = Blank(Model?.Get(context));
        if (model != null && !ModelName.IsMatch(model)) throw new CodingAgentException($"'{DisplayName}' has an invalid name of a model.");
        var previous = Blank(ContinueSession?.Get(context));
        // Anything else could be a file or an option for the agent.
        if (previous != null && !Guid.TryParseExact(previous, "D", out _)) throw new CodingAgentException("Continue session needs the session ID of an earlier run.");
        return new(prompt, session.Access, model, ReadSchema(Blank(OutputSchema?.Get(context))), previous, session.KeepSessions, session.MaxTurns, session.MaxCostUsd);
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string? ReadSchema(string? text)
    {
        if (text is null) return null;
        try
        {
            using var schema = JsonDocument.Parse(text);
            // One line, because it can be an argument of a program.
            if (text.Length <= SchemaLimit && schema.RootElement.ValueKind == JsonValueKind.Object) return JsonSerializer.Serialize(schema.RootElement);
        }
        catch (JsonException) { }
        throw new CodingAgentException("The output schema needs to be a JSON object with up to 20,000 characters.");
    }

    private void OnDone(NativeActivityContext context, ActivityInstance step)
    {
        var run = _run.Get(context)!;
        Report(context, run);
        if (context.IsCancellationRequested)
        {
            context.MarkCanceled();
            return;
        }
        var answer = run.Answer;
        if (run.Failure is { } failure)
        {
            // After an answer, the error stream can repeat a part of the work.
            if (!answer.Finished && run.Errors is { Text.Length: > 0 } errors)
                SuperExtensions.LogDiagnostic(context, "SUPER-D063",
                    $"{run.Record.Agent} ended without a result. The end of its error output: {Clean(errors, context)}");
            ExceptionDispatchInfo.Throw(failure);
        }
        Text?.Set(context, answer.Text ?? "");
        StructuredOutput?.Set(context, answer.Structured!);
        SessionId?.Set(context, answer.SessionId!);
        InputTokens?.Set(context, answer.InputTokens ?? 0);
        OutputTokens?.Set(context, answer.OutputTokens ?? 0);
        CostUsd?.Set(context, answer.CostUsd ?? 0);
        DeniedTools?.Set(context, answer.DeniedTools.ToArray());
    }

    private string Clean(ProgramErrors errors, NativeActivityContext context)
    {
        var known = errors.Without(Session(context).Secrets.Append(Prompt.Get(context)), ValueRedaction.RedactedValue);
        var text = new string(known.Select(c => c == '\n' || !char.IsControl(c) ? c : ' ').ToArray()).Trim();
        return ValueRedaction.ForRun(context).Redact(text) ?? ValueRedaction.RedactedValue;
    }

    /// <inheritdoc />
    protected override void Abort(NativeActivityAbortContext context)
    {
        // The workflow is over and cannot run another step.
        if (_run.Get(context) is { } run)
        {
            run.Kill();
            Report(context, run);
        }
        base.Abort(context);
    }

    // An object produces one record at most, so reporting it again does nothing.
    private void Report(ActivityContext context, AgentRun run)
    {
        if (run.Record.Outcome == AiCallOutcome.Unspecified) run.Record.Outcome = AiCallOutcome.Canceled;
        SuperExtensions.TryRecordAiCall(context, this, run.Record);
    }
}
