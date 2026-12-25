using System.Activities.DesignViewModels;

namespace Super.Mcp.Activities.ViewModels;

/// <summary>Studio designer for <see cref="GetMcpPrompt"/>.</summary>
public sealed class GetMcpPromptViewModel : McpViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public GetMcpPromptViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="GetMcpPrompt.Prompt"/>
    public DesignInArgument<string> Prompt { get; set; } = new();
    /// <inheritdoc cref="GetMcpPrompt.Arguments"/>
    public DesignInArgument<Dictionary<string, string>> Arguments { get; set; } = new();
    /// <inheritdoc cref="GetMcpPrompt.Text"/>
    public DesignOutArgument<string> Text { get; set; } = new();
    /// <inheritdoc cref="GetMcpPrompt.Messages"/>
    public DesignOutArgument<McpPromptMessage[]> Messages { get; set; } = new();

    /// <summary>Configures labels, order and editors.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Configure(Prompt, 0, "Prompt", GetMcpPrompt.PromptDescription, principal: true);
        Configure(Arguments, 1, "Arguments", GetMcpPrompt.ArgumentsDescription, principal: true);
        Configure(Text, 2, "Text", GetMcpPrompt.TextDescription, principal: true);
        Configure(Messages, 3, "Messages", GetMcpPrompt.MessagesDescription);
        Prompt.IsRequired = true;
    }
}
