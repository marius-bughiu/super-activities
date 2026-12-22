using System.Activities.DesignViewModels;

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
    }
}
