using System.Activities.DesignViewModels;

namespace Super.Activities.ViewModels;

/// <summary>Studio designer for a template with its data.</summary>
public sealed class RenderTemplateViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public RenderTemplateViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="RenderTemplate.Template"/>
    public DesignInArgument<string> Template { get; set; } = new();
    /// <inheritdoc cref="RenderTemplate.Data"/>
    public DesignInArgument<object> Data { get; set; } = new();
    /// <inheritdoc cref="RenderTemplate.Culture"/>
    public DesignInArgument<string> Culture { get; set; } = new();
    /// <inheritdoc cref="RenderTemplate.EncodeHtml"/>
    public DesignInArgument<bool> EncodeHtml { get; set; } = new();
    /// <inheritdoc cref="RenderTemplate.Strict"/>
    public DesignInArgument<bool> Strict { get; set; } = new();
    /// <inheritdoc cref="RenderTemplate.Result"/>
    public DesignOutArgument<string> Result { get; set; } = new();

    /// <summary>Configures the template, its data and the property help.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow.";

        ScopeDesign.Configure(Template, 0, "Template", RenderTemplate.TemplateDescription);
        Template.IsRequired = true;
        Template.IsPrincipal = true;
        TemplateDesign.Configure(Data, Culture, EncodeHtml, Strict, Result);
    }
}
