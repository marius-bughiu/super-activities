using System.Activities.DesignViewModels;
using static Super.Activities.ViewModels.ScopeDesign;

namespace Super.Activities.ViewModels;

/// <summary>Studio designer for the template or file to check and its problems.</summary>
public sealed class ValidateTemplateViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ValidateTemplateViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ValidateTemplate.Template"/>
    public DesignInArgument<string> Template { get; set; } = new();
    /// <inheritdoc cref="ValidateTemplate.TemplateFile"/>
    public DesignInArgument<string> TemplateFile { get; set; } = new();
    /// <inheritdoc cref="ValidateTemplate.IsValid"/>
    public DesignOutArgument<bool> IsValid { get; set; } = new();
    /// <inheritdoc cref="ValidateTemplate.Errors"/>
    public DesignOutArgument<TemplateError[]> Errors { get; set; } = new();

    /// <summary>Configures both sources and the property help.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow.";

        Configure(Template, 0, "Template", ValidateTemplate.TemplateDescription);
        Template.IsPrincipal = true;
        Configure(TemplateFile, 1, "Template file", ValidateTemplate.TemplateFileDescription);
        TemplateFile.IsPrincipal = true;
        Configure(IsValid, 2, "Is valid", ValidateTemplate.IsValidDescription);
        Configure(Errors, 3, "Errors", ValidateTemplate.ErrorsDescription);
    }
}
