using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security;

namespace Super.CodingAgents.Activities.ViewModels;

/// <summary>Studio designer for <see cref="CodingAgentScope"/>.</summary>
public sealed class CodingAgentScopeViewModel : CodingAgentViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public CodingAgentScopeViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CodingAgentScope.Body"/>
    public DesignProperty<ActivityAction> Body { get; set; } = new();
    /// <inheritdoc cref="CodingAgentScope.Agent"/>
    public DesignProperty<CodingAgent> Agent { get; set; } = new();
    /// <inheritdoc cref="CodingAgentScope.WorkingFolder"/>
    public DesignInArgument<string> WorkingFolder { get; set; } = new();
    /// <inheritdoc cref="CodingAgentScope.ApiKey"/>
    public DesignInArgument<SecureString> ApiKey { get; set; } = new();
    /// <inheritdoc cref="CodingAgentScope.Access"/>
    public DesignProperty<CodingAgentAccess> Access { get; set; } = new();
    /// <inheritdoc cref="CodingAgentScope.Timeout"/>
    public DesignInArgument<TimeSpan> Timeout { get; set; } = new();
    /// <inheritdoc cref="CodingAgentScope.MaxTurns"/>
    public DesignInArgument<int> MaxTurns { get; set; } = new();
    /// <inheritdoc cref="CodingAgentScope.MaxCostUsd"/>
    public DesignInArgument<decimal> MaxCostUsd { get; set; } = new();
    /// <inheritdoc cref="CodingAgentScope.KeepSessions"/>
    public DesignProperty<bool> KeepSessions { get; set; } = new();
    /// <inheritdoc cref="CodingAgentScope.Program"/>
    public DesignInArgument<string> Program { get; set; } = new();
    /// <inheritdoc cref="CodingAgentScope.EnvironmentVariables"/>
    public DesignInArgument<Dictionary<string, string>> EnvironmentVariables { get; set; } = new();
    /// <inheritdoc cref="CodingAgentScope.SecretVariables"/>
    public DesignInArgument<Dictionary<string, SecureString>> SecretVariables { get; set; } = new();

    /// <summary>Configures labels, order and editors.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Configure(Body, 0, "Body", CodingAgentScope.BodyDescription, principal: true);
        Configure(Agent, 1, "Agent", CodingAgentScope.AgentDescription, principal: true);
        Configure(WorkingFolder, 2, "Working folder", CodingAgentScope.WorkingFolderDescription, principal: true);
        Configure(ApiKey, 3, "API key", CodingAgentScope.ApiKeyDescription, principal: true);
        Configure(Access, 4, "Access", CodingAgentScope.AccessDescription, principal: true);
        Configure(Timeout, 5, "Timeout", CodingAgentScope.TimeoutDescription);
        Configure(MaxTurns, 6, "Max turns", CodingAgentScope.MaxTurnsDescription);
        Configure(MaxCostUsd, 7, "Max cost (USD)", CodingAgentScope.MaxCostUsdDescription);
        Configure(KeepSessions, 8, "Keep sessions", CodingAgentScope.KeepSessionsDescription);
        Configure(Program, 9, "Program", CodingAgentScope.ProgramDescription);
        Configure(EnvironmentVariables, 10, "Environment variables", CodingAgentScope.EnvironmentVariablesDescription);
        Configure(SecretVariables, 11, "Secret environment variables", CodingAgentScope.SecretVariablesDescription);
        Body.IsRequired = true;
        Body.Widget = new DefaultWidget { Type = ViewModelWidgetType.Container };
        WorkingFolder.IsRequired = true;
        Choose(Agent, static value => value == CodingAgent.ClaudeCode ? "Claude Code" : "Codex");
        Choose(Access, static value => value == CodingAgentAccess.ReadOnly ? "Read only" : "Edit files");
    }
}
