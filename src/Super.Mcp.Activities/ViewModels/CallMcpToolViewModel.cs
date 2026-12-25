using System.Activities.DesignViewModels;

namespace Super.Mcp.Activities.ViewModels;

/// <summary>Studio designer for <see cref="CallMcpTool"/>.</summary>
public sealed class CallMcpToolViewModel : McpViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public CallMcpToolViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CallMcpTool.Tool"/>
    public DesignInArgument<string> Tool { get; set; } = new();
    /// <inheritdoc cref="CallMcpTool.ArgumentsJson"/>
    public DesignInArgument<string> ArgumentsJson { get; set; } = new();
    /// <inheritdoc cref="CallMcpTool.Arguments"/>
    public DesignInArgument<Dictionary<string, object>> Arguments { get; set; } = new();
    /// <inheritdoc cref="CallMcpTool.Text"/>
    public DesignOutArgument<string> Text { get; set; } = new();
    /// <inheritdoc cref="CallMcpTool.IsError"/>
    public DesignOutArgument<bool> IsError { get; set; } = new();
    /// <inheritdoc cref="CallMcpTool.StructuredContent"/>
    public DesignOutArgument<string> StructuredContent { get; set; } = new();
    /// <inheritdoc cref="CallMcpTool.Content"/>
    public DesignOutArgument<string> Content { get; set; } = new();

    /// <summary>Configures labels, order and editors.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Configure(Tool, 0, "Tool", CallMcpTool.ToolDescription, principal: true);
        Configure(ArgumentsJson, 1, "Arguments (JSON)", CallMcpTool.ArgumentsJsonDescription, principal: true);
        Configure(Arguments, 2, "Arguments", CallMcpTool.ArgumentsDescription, principal: true);
        Configure(Text, 3, "Text", CallMcpTool.TextDescription, principal: true);
        Configure(IsError, 4, "Is error", CallMcpTool.IsErrorDescription, principal: true);
        Configure(StructuredContent, 5, "Structured content", CallMcpTool.StructuredContentDescription);
        Configure(Content, 6, "Content", CallMcpTool.ContentDescription);
        Tool.IsRequired = true;
    }
}
