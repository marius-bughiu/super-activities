using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security;

namespace Super.Extensions.ViewModels;

/// <summary>
/// Modern Studio designer view-model for <see cref="SuperInitialize"/>. Activity-mapped property
/// names/types must match the activity; extra display-only properties (e.g. the info note) are allowed.
/// </summary>
public class SuperInitializeViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the activity designer with Studio's design services.</summary>
    public SuperInitializeViewModel(IDesignServices services) : base(services)
    {
    }

    /// <summary>Display-only info note rendered as a TextBlock widget (not an activity property).</summary>
    public DesignProperty<string> Note { get; set; } = new DesignProperty<string>();
    /// <inheritdoc cref="SuperInitialize.RobotName"/>
    public DesignInArgument<string> RobotName { get; set; } = new();
    /// <inheritdoc cref="SuperInitialize.FolderName"/>
    public DesignInArgument<string> FolderName { get; set; } = new();
    /// <inheritdoc cref="SuperInitialize.TenantName"/>
    public DesignInArgument<string> TenantName { get; set; } = new();
    /// <inheritdoc cref="SuperInitialize.OrganizationId"/>
    public DesignInArgument<string> OrganizationId { get; set; } = new();
    /// <inheritdoc cref="SuperInitialize.Configuration"/>
    public DesignInArgument<Dictionary<string, string>> Configuration { get; set; } = new();
    /// <inheritdoc cref="SuperInitialize.Credentials"/>
    public DesignInArgument<Dictionary<string, SecureString>> Credentials { get; set; } = new();
    /// <inheritdoc cref="SuperInitialize.TraceParent"/>
    public DesignInArgument<string> TraceParent { get; set; } = new();
    /// <inheritdoc cref="SuperInitialize.TraceState"/>
    public DesignInArgument<string> TraceState { get; set; } = new();
    /// <inheritdoc cref="SuperInitialize.AdditionalEvents"/>
    public DesignProperty<WorkflowEvents> AdditionalEvents { get; set; } = new();

    /// <summary>Configures the placement note, optional inputs and additional event choices.</summary>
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
        Note.Value = "Place **Super Initialize** first in each entry point, including test cases. " +
                     "Only **Load Configuration** can precede it in the same Sequence. " +
                     "Optional job labels are visible to extensions.";
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow and in activity telemetry.";
        RobotName.DisplayName = "Robot name";
        RobotName.Tooltip = SuperInitialize.RobotNameDescription;
        FolderName.DisplayName = "Folder name";
        FolderName.Tooltip = SuperInitialize.FolderNameDescription;
        TenantName.DisplayName = "Tenant name";
        TenantName.Tooltip = SuperInitialize.TenantNameDescription;
        OrganizationId.DisplayName = "Organization ID";
        OrganizationId.Tooltip = SuperInitialize.OrganizationIdDescription;
        Configuration.DisplayName = "Configuration";
        Configuration.Tooltip = SuperInitialize.ConfigurationDescription;
        Credentials.DisplayName = "Credentials";
        Credentials.Tooltip = SuperInitialize.CredentialsDescription;

        TraceParent.DisplayName = "Trace parent";
        TraceParent.Tooltip = SuperInitialize.TraceParentDescription;
        TraceState.DisplayName = "Trace state";
        TraceState.Tooltip = SuperInitialize.TraceStateDescription;

        AdditionalEvents.DisplayName = "Additional events";
        AdditionalEvents.Tooltip = SuperInitialize.AdditionalEventsDescription;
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
