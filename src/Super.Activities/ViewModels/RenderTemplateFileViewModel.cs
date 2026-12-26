using System.Activities.DesignViewModels;

namespace Super.Activities.ViewModels;

/// <summary>Studio designer for a template file with its data.</summary>
public sealed class RenderTemplateFileViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public RenderTemplateFileViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="RenderTemplateFile.TemplateFile"/>
    public DesignInArgument<string> TemplateFile { get; set; } = new();
    /// <inheritdoc cref="RenderTemplateFile.Data"/>
    public DesignInArgument<object> Data { get; set; } = new();
    /// <inheritdoc cref="RenderTemplateFile.Culture"/>
    public DesignInArgument<string> Culture { get; set; } = new();
    /// <inheritdoc cref="RenderTemplateFile.EncodeHtml"/>
    public DesignInArgument<bool> EncodeHtml { get; set; } = new();
    /// <inheritdoc cref="RenderTemplateFile.Strict"/>
    public DesignInArgument<bool> Strict { get; set; } = new();
    /// <inheritdoc cref="RenderTemplateFile.Result"/>
    public DesignOutArgument<string> Result { get; set; } = new();

    /// <summary>Configures the template, its data and the property help.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow.";

        ScopeDesign.Configure(TemplateFile, 0, "Template file", RenderTemplateFile.TemplateFileDescription);
        TemplateFile.IsRequired = true;
        TemplateFile.IsPrincipal = true;
        TemplateDesign.Configure(Data, Culture, EncodeHtml, Strict, Result);
    }
}
