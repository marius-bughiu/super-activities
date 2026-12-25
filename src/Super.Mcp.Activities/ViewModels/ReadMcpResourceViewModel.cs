using System.Activities.DesignViewModels;

namespace Super.Mcp.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ReadMcpResource"/>.</summary>
public sealed class ReadMcpResourceViewModel : McpViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ReadMcpResourceViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ReadMcpResource.Uri"/>
    public DesignInArgument<string> Uri { get; set; } = new();
    /// <inheritdoc cref="ReadMcpResource.Text"/>
    public DesignOutArgument<string> Text { get; set; } = new();
    /// <inheritdoc cref="ReadMcpResource.Contents"/>
    public DesignOutArgument<McpResourceContent[]> Contents { get; set; } = new();

    /// <summary>Configures labels, order and editors.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        Configure(Uri, 0, "URI", ReadMcpResource.UriDescription, principal: true);
        Configure(Text, 1, "Text", ReadMcpResource.TextDescription, principal: true);
        Configure(Contents, 2, "Contents", ReadMcpResource.ContentsDescription);
        Uri.IsRequired = true;
    }
}
