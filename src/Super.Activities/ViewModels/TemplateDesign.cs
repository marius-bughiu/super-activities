using System.Activities.DesignViewModels;

namespace Super.Activities.ViewModels;

// Gives both render activities the same fields after the template.
internal static class TemplateDesign
{
    internal static void Configure(DesignInArgument<object> data, DesignInArgument<string> culture, DesignInArgument<bool> encodeHtml,
        DesignInArgument<bool> strict, DesignOutArgument<string> result)
    {
        ScopeDesign.Configure(data, 1, "Data", TemplateStep.DataDescription);
        data.IsRequired = true;
        data.IsPrincipal = true;
        ScopeDesign.Configure(culture, 2, "Culture", TemplateStep.CultureDescription);
        ScopeDesign.Configure(encodeHtml, 3, "Encode HTML", TemplateStep.EncodeHtmlDescription);
        ScopeDesign.Configure(strict, 4, "Strict", TemplateStep.StrictDescription);
        ScopeDesign.Configure(result, 5, "Result", RenderTemplate.ResultDescription);
    }
}
