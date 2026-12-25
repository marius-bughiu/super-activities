using System.Activities.DesignViewModels;

namespace Super.Mcp.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ListMcpResources"/>.</summary>
public sealed class ListMcpResourcesViewModel : McpViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ListMcpResourcesViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ListMcpResources.Resources"/>
    public DesignOutArgument<McpResource[]> Resources { get; set; } = new();

    /// <summary>Configures labels, order and editors.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Configure(Resources, 0, "Resources", ListMcpResources.ResourcesDescription, principal: true);
    }
}
