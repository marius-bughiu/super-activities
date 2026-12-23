using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Extensions.ViewModels;

/// <summary>Studio designer for <see cref="LinkTraceFromItem"/>.</summary>
public sealed class LinkTraceFromItemViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public LinkTraceFromItemViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="LinkTraceFromItem.SpecificContent"/>
    public DesignInArgument<Dictionary<string, object>> SpecificContent { get; set; } = new();
    /// <inheritdoc cref="LinkTraceFromItem.QueueName"/>
    public DesignInArgument<string> QueueName { get; set; } = new();
    /// <inheritdoc cref="LinkTraceFromItem.ItemId"/>
    public DesignInArgument<string> ItemId { get; set; } = new();
    /// <inheritdoc cref="LinkTraceFromItem.Linked"/>
    public DesignOutArgument<bool> Linked { get; set; } = new();

    /// <summary>Shows the main properties on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
        SpecificContent.DisplayName = "Specific content";
        SpecificContent.Tooltip = LinkTraceFromItem.SpecificContentDescription;
        SpecificContent.IsPrincipal = true;
        SpecificContent.IsRequired = true;
        QueueName.DisplayName = "Queue name";
        QueueName.Tooltip = LinkTraceFromItem.QueueNameDescription;
        QueueName.IsPrincipal = true;
        ItemId.DisplayName = "Item ID";
        ItemId.Tooltip = LinkTraceFromItem.ItemIdDescription;
        Linked.DisplayName = "Linked";
        Linked.Tooltip = LinkTraceFromItem.LinkedDescription;
    }
}
