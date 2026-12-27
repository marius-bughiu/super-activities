using System.Activities.DesignViewModels;

namespace SampleCompany.Activities.ViewModels;

public sealed class FormatCaseReferenceViewModel : DesignPropertiesViewModel
{
    public FormatCaseReferenceViewModel(IDesignServices services) : base(services) { }

    public DesignInArgument<int> Number { get; set; } = new();
    public DesignOutArgument<string> Reference { get; set; } = new();

    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow.";

        Number.DisplayName = "Case number";
        Number.Tooltip = FormatCaseReference.NumberHelp;
        Number.IsRequired = true;
        Number.IsPrincipal = true;
        Number.OrderIndex = 0;

        Reference.DisplayName = "Case reference";
        Reference.Tooltip = FormatCaseReference.ReferenceHelp;
        Reference.OrderIndex = 1;
    }
}
