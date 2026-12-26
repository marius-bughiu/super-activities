using System.Activities.DesignViewModels;

namespace Super.CodingAgents.Activities.ViewModels;

/// <summary>Studio designer for <see cref="RunCodingAgent"/>.</summary>
public sealed class RunCodingAgentViewModel : CodingAgentViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public RunCodingAgentViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="RunCodingAgent.Prompt"/>
    public DesignInArgument<string> Prompt { get; set; } = new();
    /// <inheritdoc cref="RunCodingAgent.OutputSchema"/>
    public DesignInArgument<string> OutputSchema { get; set; } = new();
    /// <inheritdoc cref="RunCodingAgent.Model"/>
    public DesignInArgument<string> Model { get; set; } = new();
    /// <inheritdoc cref="RunCodingAgent.ContinueSession"/>
    public DesignInArgument<string> ContinueSession { get; set; } = new();
    /// <inheritdoc cref="RunCodingAgent.Text"/>
    public DesignOutArgument<string> Text { get; set; } = new();
    /// <inheritdoc cref="RunCodingAgent.StructuredOutput"/>
    public DesignOutArgument<string> StructuredOutput { get; set; } = new();
    /// <inheritdoc cref="RunCodingAgent.SessionId"/>
    public DesignOutArgument<string> SessionId { get; set; } = new();
    /// <inheritdoc cref="RunCodingAgent.InputTokens"/>
    public DesignOutArgument<long> InputTokens { get; set; } = new();
    /// <inheritdoc cref="RunCodingAgent.OutputTokens"/>
    public DesignOutArgument<long> OutputTokens { get; set; } = new();
    /// <inheritdoc cref="RunCodingAgent.CostUsd"/>
    public DesignOutArgument<decimal> CostUsd { get; set; } = new();
    /// <inheritdoc cref="RunCodingAgent.DeniedTools"/>
    public DesignOutArgument<string[]> DeniedTools { get; set; } = new();

    /// <summary>Configures labels and order.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Configure(Prompt, 0, "Prompt", RunCodingAgent.PromptDescription, principal: true);
        Configure(OutputSchema, 1, "Output schema (JSON)", RunCodingAgent.OutputSchemaDescription);
        Configure(Model, 2, "Model", RunCodingAgent.ModelDescription);
        Configure(ContinueSession, 3, "Continue session", RunCodingAgent.ContinueSessionDescription);
        Configure(Text, 4, "Text", RunCodingAgent.TextDescription, principal: true);
        Configure(StructuredOutput, 5, "Structured output (JSON)", RunCodingAgent.StructuredOutputDescription);
        Configure(SessionId, 6, "Session ID", RunCodingAgent.SessionIdDescription);
        Configure(InputTokens, 7, "Input tokens", RunCodingAgent.InputTokensDescription);
        Configure(OutputTokens, 8, "Output tokens", RunCodingAgent.OutputTokensDescription);
        Configure(CostUsd, 9, "Cost (USD)", RunCodingAgent.CostUsdDescription);
        Configure(DeniedTools, 10, "Denied tools", RunCodingAgent.DeniedToolsDescription);
        Prompt.IsRequired = true;
    }
}
