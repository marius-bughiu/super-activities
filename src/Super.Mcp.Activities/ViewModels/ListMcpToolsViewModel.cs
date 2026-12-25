using System.Activities.DesignViewModels;

namespace Super.Mcp.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ListMcpTools"/>.</summary>
public sealed class ListMcpToolsViewModel : McpViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ListMcpToolsViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ListMcpTools.Tools"/>
    public DesignOutArgument<McpTool[]> Tools { get; set; } = new();

    /// <summary>Configures labels, order and editors.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Configure(Tools, 0, "Tools", ListMcpTools.ToolsDescription, principal: true);
    }
}
