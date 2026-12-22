using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Extensions.ViewModels;

/// <summary>
/// Modern Studio designer view-model for <see cref="SuperInitialize"/>. Activity-mapped property
/// names/types must match the activity; extra display-only properties (e.g. the info note) are allowed.
/// </summary>
public class SuperInitializeViewModel : DesignPropertiesViewModel
{
    public SuperInitializeViewModel(IDesignServices services) : base(services)
    {
    }

    /// <summary>Display-only info note rendered as a TextBlock widget (not an activity property).</summary>
    public DesignProperty<string> Note { get; set; } = new DesignProperty<string>();
    public DesignInArgument<string> RobotName { get; set; } = new();
    public DesignInArgument<string> FolderName { get; set; } = new();
    public DesignInArgument<string> TenantName { get; set; } = new();
    public DesignInArgument<string> OrganizationId { get; set; } = new();
    public DesignProperty<WorkflowEvents> AdditionalEvents { get; set; } = new();

    protected override void InitializeModel()
    {
        base.InitializeModel();

        Note.OrderIndex = 0;
        Note.IsVisible = true;
        Note.Widget = new TextBlockWidget
        {
            Level = TextBlockWidgetLevel.Info,
            Multiline = true,
        };
        Note.Value = SuperInitialize.MagicLabel + " Place **Super Initialize** first in each entry point. " +
                     "Optional job labels are visible to extensions.";
        RobotName.DisplayName = "Robot name";
        FolderName.DisplayName = "Folder name";
        TenantName.DisplayName = "Tenant name";
        OrganizationId.DisplayName = "Organization ID";

        AdditionalEvents.DisplayName = "Additional events";
        AdditionalEvents.Tooltip = "Select the event categories your project extensions need. " +
                                   "The workflow sets up tracking before the first activity runs.";
        AdditionalEvents.Widget = new DefaultWidget { Type = ViewModelWidgetType.MultiSelect };
        // The workflow stores one literal flags value. Empty and full selections represent None and All.
        var choices = new Dictionary<WorkflowEvents, string>
        {
            [WorkflowEvents.Lifecycle] = "Run lifecycle",
            [WorkflowEvents.Faults] = "Activity faults",
            [WorkflowEvents.Hierarchy] = "Activity hierarchy",
            [WorkflowEvents.Bookmarks] = "Bookmark resumptions",
            [WorkflowEvents.Cancellation] = "Cancellation requests"
        };
        AdditionalEvents.ConfigureDataSource(source => source
            .WithId(category => category.ToString())
            .WithLabel(category => choices[category])
            .WithData(choices.Keys.ToArray())
            .WithMultipleSelection<WorkflowEvents>(
                selected => selected.Aggregate(WorkflowEvents.None, (events, category) => events | category),
                events => choices.Keys.Where(category => events.HasFlag(category)).ToArray()));
    }
}
