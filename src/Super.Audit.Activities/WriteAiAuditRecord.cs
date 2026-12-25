using System.Activities;
using System.ComponentModel;
using Super.Extensions;

namespace Super.Audit.Activities;

/// <summary>Writes one audit record of a call to a model, a tool or an agent that another activity made.</summary>
[DisplayName(DefaultDisplayName)]
[Description("Writes one audit record of an AI call that another activity made. By default it has no text of the prompt or the answer.")]
public sealed class WriteAiAuditRecord : CodeActivity, ISuppressArgumentCapture
{
    private const string DefaultDisplayName = "Write AI Audit Record";
    internal const string OutcomeDescription = "How the call ended. Select one. If the AI activity continues on error, check its result first. A record of a failed or blocked call matters as much as one of a completed call.";
    internal const string RequireRecordDescription = "Fail this step if no destination accepts the record. Off by default, so that a missing record does not stop the job.";
    internal const string AcceptedDescription = "True when a destination accepted the record into its queue. Delivery can still fail.";
    internal const string ProviderDescription = "Provider of the model, such as openai, anthropic or aws.bedrock. Use a fixed name of your own for others.";
    internal const string ModelDescription = "Requested model or deployment.";
    internal const string ToolDescription = "Name of the tool that the call ran, if any.";
    internal const string InputDescription = "Exact prompt or arguments. The record contains a keyed hash, or none without a redaction credential, and a redacted preview only if the project turns on AI text previews.";
    internal const string OutputDescription = "Exact answer or result. The record contains a keyed hash, or none without a redaction credential, and a redacted preview only if the project turns on AI text previews.";
    internal const string OperationDescription = "What was asked for, such as chat, generate_content, execute_tool or invoke_agent.";
    internal const string AgentDescription = "Name of the agent, if any.";
    internal const string ServerDescription = "Host name or label of the endpoint or MCP server. Do not enter a URL, which can contain a credential.";
    internal const string ResponseModelDescription = "Model that the answer names.";
    internal const string ResponseIdDescription = "The provider's ID of the answer.";
    internal const string ConversationIdDescription = "ID that connects the calls of one conversation or agent session.";
    internal const string InputTokensDescription = "Input tokens as the provider reports them. Leave it empty or pass Nothing or null if the answer has none.";
    internal const string OutputTokensDescription = "Output tokens as the provider reports them. Leave it empty or pass Nothing or null if the answer has none.";
    internal const string CostDescription = "Cost as the provider reports it. Leave it empty or pass Nothing or null if the answer has none.";
    internal const string CostCurrencyDescription = "Currency or unit of the cost, such as USD.";
    internal const string DurationDescription = "Time from the request to the answer.";
    internal const string ErrorTypeDescription = "Exception class or error code of a failed call. Other text, such as a message, is left out.";
    internal const string VerdictDescription = "Result of a guardrail, such as allow or block.";
    internal const string DecisionDescription = "Result of an approval, such as approved or rejected.";
    internal const string ApproverDescription = "Who decided. Prefer a user name or ID to an email address, which the default redaction masks.";
    internal const string DecisionTimeDescription = "When the approver decided. A time without a zone counts as local time of the Robot.";

    /// <summary>Creates a Write AI Audit Record activity.</summary>
    public WriteAiAuditRecord() => DisplayName = DefaultDisplayName;

    /// <summary>How the call ended. A fixed value, so use one activity for each way a call can end.</summary>
    [Description(OutcomeDescription)]
    public AiCallOutcome Outcome { get; set; }

    /// <summary>Provider of the model, such as openai, anthropic or aws.bedrock. Use a fixed name of your own for others.</summary>
    [Description(ProviderDescription)]
    public InArgument<string>? Provider { get; set; }

    /// <summary>Requested model or deployment.</summary>
    [Description(ModelDescription)]
    public InArgument<string>? Model { get; set; }

    /// <summary>Name of the tool that the call ran, if any.</summary>
    [Description(ToolDescription)]
    public InArgument<string>? Tool { get; set; }

    /// <summary>Exact prompt or arguments. The record contains a keyed hash, or none without a redaction credential, and a redacted preview only if the project turns on AI text previews.</summary>
    [Description(InputDescription)]
    public InArgument<string>? Input { get; set; }

    /// <summary>Exact answer or result. The record contains a keyed hash, or none without a redaction credential, and a redacted preview only if the project turns on AI text previews.</summary>
    [Description(OutputDescription)]
    public InArgument<string>? Output { get; set; }

    /// <summary>What was asked for, such as chat, generate_content, execute_tool or invoke_agent.</summary>
    [Description(OperationDescription)]
    public InArgument<string>? Operation { get; set; }

    /// <summary>Name of the agent, if any.</summary>
    [Description(AgentDescription)]
    public InArgument<string>? Agent { get; set; }

    /// <summary>Host name or label of the endpoint or MCP server. Do not enter a URL, which can contain a credential.</summary>
    [Description(ServerDescription)]
    public InArgument<string>? Server { get; set; }

    /// <summary>Model that the answer names.</summary>
    [Description(ResponseModelDescription)]
    public InArgument<string>? ResponseModel { get; set; }

    /// <summary>The provider's ID of the answer.</summary>
    [Description(ResponseIdDescription)]
    public InArgument<string>? ResponseId { get; set; }

    /// <summary>ID that connects the calls of one conversation or agent session.</summary>
    [Description(ConversationIdDescription)]
    public InArgument<string>? ConversationId { get; set; }

    /// <summary>Input tokens as the provider reports them. Leave it empty or pass Nothing or null if the answer has none.</summary>
    [Description(InputTokensDescription)]
    public InArgument<long?>? InputTokens { get; set; }

    /// <summary>Output tokens as the provider reports them. Leave it empty or pass Nothing or null if the answer has none.</summary>
    [Description(OutputTokensDescription)]
    public InArgument<long?>? OutputTokens { get; set; }

    /// <summary>Cost as the provider reports it. Leave it empty or pass Nothing or null if the answer has none.</summary>
    [Description(CostDescription)]
    public InArgument<decimal?>? Cost { get; set; }

    /// <summary>Currency or unit of the cost, such as USD.</summary>
    [Description(CostCurrencyDescription)]
    public InArgument<string>? CostCurrency { get; set; }

    /// <summary>Time from the request to the answer.</summary>
    [Description(DurationDescription)]
    public InArgument<TimeSpan?>? Duration { get; set; }

    /// <summary>Exception class or error code of a failed call. Other text, such as a message, is left out.</summary>
    [Description(ErrorTypeDescription)]
    public InArgument<string>? ErrorType { get; set; }

    /// <summary>Result of a guardrail, such as allow or block.</summary>
    [Description(VerdictDescription)]
    public InArgument<string>? Verdict { get; set; }

    /// <summary>Result of an approval, such as approved or rejected.</summary>
    [Description(DecisionDescription)]
    public InArgument<string>? Decision { get; set; }

    /// <summary>Who decided. Prefer a user name or ID to an email address, which the default redaction masks.</summary>
    [Description(ApproverDescription)]
    public InArgument<string>? Approver { get; set; }

    /// <summary>When the approver decided. A time without a zone counts as local time of the Robot.</summary>
    [Description(DecisionTimeDescription)]
    public InArgument<DateTime?>? DecisionTime { get; set; }

    /// <summary>Whether this step fails if no destination accepts the record.</summary>
    [Description(RequireRecordDescription)]
    public bool RequireRecord { get; set; }

    /// <summary>True when a destination accepted the record into its queue.</summary>
    [Description(AcceptedDescription)]
    public OutArgument<bool>? Accepted { get; set; } = new();

    /// <summary>Shares the workflow's configuration state with Super Initialize.</summary>
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        if (Outcome == AiCallOutcome.Unspecified || !Enum.IsDefined(Outcome))
            metadata.AddValidationError($"'{DisplayName}' requires an Outcome.");
        if (new[] { Provider, Model, Tool, Agent }.All(value => value?.Expression == null))
            metadata.AddValidationError($"'{DisplayName}' requires a Provider, Model, Tool or Agent.");
        SuperExtensions.RegisterConfiguration(metadata);
    }

    /// <summary>Writes the record.</summary>
    /// <exception cref="InvalidOperationException">No destination accepted the record and <see cref="RequireRecord"/> is on.</exception>
    protected override void Execute(CodeActivityContext context)
    {
        bool accepted = SuperExtensions.TryRecordAiCall(context, this, new AiCall
        {
            OfEarlierStep = true,
            Outcome = Outcome,
            Provider = Provider?.Get(context),
            Model = Model?.Get(context),
            Tool = Tool?.Get(context),
            Input = Input?.Get(context),
            Output = Output?.Get(context),
            Operation = Operation?.Get(context),
            Agent = Agent?.Get(context),
            Server = Server?.Get(context),
            ResponseModel = ResponseModel?.Get(context),
            ResponseId = ResponseId?.Get(context),
            ConversationId = ConversationId?.Get(context),
            InputTokens = InputTokens?.Get(context),
            OutputTokens = OutputTokens?.Get(context),
            Cost = Cost?.Get(context),
            CostCurrency = CostCurrency?.Get(context),
            Duration = Duration?.Get(context),
            ErrorType = ErrorType?.Get(context),
            Verdict = Verdict?.Get(context),
            Decision = Decision?.Get(context),
            Approver = Approver?.Get(context),
            // A DateTime variable that nobody set holds the default value.
            DecisionTime = DecisionTime?.Get(context) is { } time && time != default ? new DateTimeOffset(time.ToUniversalTime()) : null
        });
        Accepted?.Set(context, accepted);
        if (RequireRecord && !accepted)
            throw new InvalidOperationException("No destination accepted the AI audit record. Check Super Initialize and the destinations. " +
                "The event log and standard output take AI records only with their AllEvents option.");
    }
}
