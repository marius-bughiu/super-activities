using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using Super.Extensions;

namespace Super.Audit.Activities.ViewModels;

/// <summary>Studio designer for <see cref="WriteAiAuditRecord"/>.</summary>
public sealed class WriteAiAuditRecordViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public WriteAiAuditRecordViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="WriteAiAuditRecord.Outcome"/>
    public DesignProperty<AiCallOutcome> Outcome { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.Provider"/>
    public DesignInArgument<string> Provider { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.Model"/>
    public DesignInArgument<string> Model { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.Tool"/>
    public DesignInArgument<string> Tool { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.Input"/>
    public DesignInArgument<string> Input { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.Output"/>
    public DesignInArgument<string> Output { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.Operation"/>
    public DesignInArgument<string> Operation { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.Agent"/>
    public DesignInArgument<string> Agent { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.Server"/>
    public DesignInArgument<string> Server { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.ResponseModel"/>
    public DesignInArgument<string> ResponseModel { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.ResponseId"/>
    public DesignInArgument<string> ResponseId { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.ConversationId"/>
    public DesignInArgument<string> ConversationId { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.InputTokens"/>
    public DesignInArgument<long?> InputTokens { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.OutputTokens"/>
    public DesignInArgument<long?> OutputTokens { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.Cost"/>
    public DesignInArgument<decimal?> Cost { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.CostCurrency"/>
    public DesignInArgument<string> CostCurrency { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.Duration"/>
    public DesignInArgument<TimeSpan?> Duration { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.ErrorType"/>
    public DesignInArgument<string> ErrorType { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.Verdict"/>
    public DesignInArgument<string> Verdict { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.Decision"/>
    public DesignInArgument<string> Decision { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.Approver"/>
    public DesignInArgument<string> Approver { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.DecisionTime"/>
    public DesignInArgument<DateTime?> DecisionTime { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.RequireRecord"/>
    public DesignProperty<bool> RequireRecord { get; set; } = new();

    /// <inheritdoc cref="WriteAiAuditRecord.Accepted"/>
    public DesignOutArgument<bool> Accepted { get; set; } = new();

    /// <summary>Shows what identifies the call on the activity card and the details in the property panel.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
        int order = 0;
        void Configure(DesignProperty property, string label, string description, bool principal = false)
        {
            property.OrderIndex = order++;
            property.DisplayName = label;
            property.Tooltip = description;
            property.IsPrincipal = principal;
        }

        Configure(Outcome, "Outcome", WriteAiAuditRecord.OutcomeDescription, principal: true);
        Outcome.IsRequired = true;
        Outcome.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        Outcome.ConfigureDataSource(source => source
            .WithId(value => value.ToString())
            .WithLabel(value => value == AiCallOutcome.Unspecified ? "Select an outcome" : value.ToString())
            .WithData(Enum.GetValues<AiCallOutcome>()));
        Configure(Provider, "Provider", WriteAiAuditRecord.ProviderDescription, principal: true);
        Configure(Model, "Model", WriteAiAuditRecord.ModelDescription, principal: true);
        Configure(Tool, "Tool", WriteAiAuditRecord.ToolDescription, principal: true);
        Configure(Input, "Input", WriteAiAuditRecord.InputDescription, principal: true);
        Configure(Output, "Output", WriteAiAuditRecord.OutputDescription, principal: true);
        Configure(Operation, "Operation", WriteAiAuditRecord.OperationDescription);
        Configure(Agent, "Agent", WriteAiAuditRecord.AgentDescription);
        Configure(Server, "Server", WriteAiAuditRecord.ServerDescription);
        Configure(ResponseModel, "Response model", WriteAiAuditRecord.ResponseModelDescription);
        Configure(ResponseId, "Response ID", WriteAiAuditRecord.ResponseIdDescription);
        Configure(ConversationId, "Conversation ID", WriteAiAuditRecord.ConversationIdDescription);
        Configure(InputTokens, "Input tokens", WriteAiAuditRecord.InputTokensDescription);
        Configure(OutputTokens, "Output tokens", WriteAiAuditRecord.OutputTokensDescription);
        Configure(Cost, "Cost", WriteAiAuditRecord.CostDescription);
        Configure(CostCurrency, "Cost currency", WriteAiAuditRecord.CostCurrencyDescription);
        Configure(Duration, "Duration", WriteAiAuditRecord.DurationDescription);
        Configure(ErrorType, "Error type", WriteAiAuditRecord.ErrorTypeDescription);
        Configure(Verdict, "Guardrail verdict", WriteAiAuditRecord.VerdictDescription);
        Configure(Decision, "Approval decision", WriteAiAuditRecord.DecisionDescription);
        Configure(Approver, "Approver", WriteAiAuditRecord.ApproverDescription);
        Configure(DecisionTime, "Decision time", WriteAiAuditRecord.DecisionTimeDescription);
        Configure(RequireRecord, "Require record", WriteAiAuditRecord.RequireRecordDescription);
        RequireRecord.Widget = new DefaultWidget { Type = ViewModelWidgetType.Toggle };
        Configure(Accepted, "Accepted", WriteAiAuditRecord.AcceptedDescription);
    }
}
