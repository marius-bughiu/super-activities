namespace Super.Extensions;

/// <summary>How a call to a model, a tool or an agent ended.</summary>
public enum AiCallOutcome
{
    /// <summary>The caller set no result. A record says <c>failed</c>, because an exception usually prevented it.</summary>
    Unspecified,
    /// <summary>The provider, tool or agent answered.</summary>
    Completed,
    /// <summary>The call ended with an error.</summary>
    Failed,
    /// <summary>The job or a timeout canceled the call.</summary>
    Canceled,
    /// <summary>A guardrail, an allow-list, a budget or a reviewer stopped the call. Nothing was sent, or the answer was not used.</summary>
    Blocked,
}

/// <summary>
/// Describes one call to a model, a tool or an agent for its audit record. Create one object for each call, fill
/// it in while the call runs and pass it to <c>SuperExtensions.TryRecordAiCall</c> in a <c>finally</c> block.
/// </summary>
/// <remarks>
/// A property without a value is left out of the record. Super redacts each text and leaves it out above 512
/// characters. <see cref="Input"/> and <see cref="Output"/> never appear as text unless the process turns on previews.
/// The first report describes the call. Changes to the object after it have no effect on the record.
/// </remarks>
public sealed class AiCall
{
    private readonly object _gate = new();
    private SecurityRecord? _refused;
    private bool _recorded;

    /// <summary>Set by a step that reports the call of an earlier step, so that the counter can tell that it is not a second one.</summary>
    internal bool OfEarlierStep { get; init; }

    /// <summary>How the call ended. Leave it unset until the call has a result.</summary>
    public AiCallOutcome Outcome { get; set; }

    /// <summary>What was asked for, as in <c>gen_ai.operation.name</c>: <c>chat</c>, <c>execute_tool</c> or <c>invoke_agent</c>.</summary>
    public string? Operation { get; set; }

    /// <summary>Provider of the model, as in <c>gen_ai.provider.name</c>: <c>openai</c>, <c>anthropic</c> or your own fixed name.</summary>
    public string? Provider { get; set; }

    /// <summary>Requested model or deployment.</summary>
    public string? Model { get; set; }

    /// <summary>Model that the answer names.</summary>
    public string? ResponseModel { get; set; }

    /// <summary>The provider's ID of the answer.</summary>
    public string? ResponseId { get; set; }

    /// <summary>ID that connects the calls of one conversation or agent session.</summary>
    public string? ConversationId { get; set; }

    /// <summary>Name of the agent.</summary>
    public string? Agent { get; set; }

    /// <summary>Name of the tool.</summary>
    public string? Tool { get; set; }

    /// <summary>Method of the Model Context Protocol, such as <c>tools/call</c>.</summary>
    public string? McpMethod { get; set; }

    /// <summary>Host name or fixed label of the endpoint or MCP server. Do not pass a URL, which can contain a credential.</summary>
    public string? Server { get; set; }

    /// <summary>The exact prompt or arguments. A record contains a keyed hash, or none when the run has no key, and a redacted preview only if the project turns that on.</summary>
    public string? Input { get; set; }

    /// <summary>The exact answer or result. A record contains a keyed hash, or none when the run has no key, and a redacted preview only if the project turns that on.</summary>
    public string? Output { get; set; }

    // For companion packages whose texts must never leave the job, also not as a preview.
    internal bool WithoutPreviews { get; init; }

    /// <summary>Input tokens as the provider reports them. Do not count or estimate them yourself.</summary>
    public long? InputTokens { get; set; }

    /// <summary>Output tokens as the provider reports them. Do not count or estimate them yourself.</summary>
    public long? OutputTokens { get; set; }

    /// <summary>Cost as the provider reports it.</summary>
    public decimal? Cost { get; set; }

    /// <summary>Currency or unit of <see cref="Cost"/>, such as <c>USD</c>.</summary>
    public string? CostCurrency { get; set; }

    /// <summary>Time from the request to the answer.</summary>
    public TimeSpan? Duration { get; set; }

    /// <summary>Exception class or error code of a failed call. Never pass a message. A value with other characters than ASCII letters, digits and <c>. _ + ` : # -</c> is left out.</summary>
    public string? ErrorType { get; set; }

    /// <summary>Result of a guardrail, such as <c>allow</c> or <c>block</c>.</summary>
    public string? Verdict { get; set; }

    /// <summary>Result of an approval, such as <c>approved</c> or <c>rejected</c>.</summary>
    public string? Decision { get; set; }

    /// <summary>Who decided. Prefer an ID to an email address, which the default redaction masks.</summary>
    public string? Approver { get; set; }

    /// <summary>When the approver decided.</summary>
    public DateTimeOffset? DecisionTime { get; set; }

    // A catch and a finally block can both report the same call. A refused record can already be in ETW, which never
    // accepts anything, so another attempt offers the same record with the same ID.
    internal bool RecordOnce(Func<SecurityRecord> create, Func<SecurityRecord, bool> offer)
    {
        lock (_gate)
        {
            if (_recorded) return true;
            _refused ??= create();
            if (_recorded = offer(_refused)) _refused = null;
            return _recorded;
        }
    }
}
