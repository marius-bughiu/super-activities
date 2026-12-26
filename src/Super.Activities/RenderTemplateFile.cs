using System.Activities;
using System.ComponentModel;

namespace Super.Activities;

/// <summary>Fills a template file of the project with data. The file can include other files of the project.</summary>
[DisplayName("Render Template File")]
[Description("Fills a template file with values, rows and conditions. The file can include other files of the project.")]
public sealed class RenderTemplateFile : CodeActivity
{
    internal const string TemplateFileDescription = "Path of a UTF-8 file in the project folder, such as Templates/invoice.html.";
    private const string Name = "Render Template File";

    /// <summary>Creates a step that encodes values for HTML and raises an error for an unknown name.</summary>
    public RenderTemplateFile() => DisplayName = Name;

    /// <summary>Path of the template relative to the project folder.</summary>
    [RequiredArgument, Description(TemplateFileDescription)]
    public InArgument<string> TemplateFile { get; set; } = new();

    /// <inheritdoc cref="RenderTemplate.Data"/>
    [RequiredArgument, Description(TemplateStep.DataDescription)]
    public InArgument<object> Data { get; set; } = new();

    /// <inheritdoc cref="RenderTemplate.Culture"/>
    [Description(TemplateStep.CultureDescription)]
    public InArgument<string> Culture { get; set; } = new();

    /// <inheritdoc cref="RenderTemplate.EncodeHtml"/>
    [Description(TemplateStep.EncodeHtmlDescription)]
    public InArgument<bool> EncodeHtml { get; set; } = true;

    /// <inheritdoc cref="RenderTemplate.Strict"/>
    [Description(TemplateStep.StrictDescription)]
    public InArgument<bool> Strict { get; set; } = true;

    /// <inheritdoc cref="RenderTemplate.Result"/>
    [Description(RenderTemplate.ResultDescription)]
    public OutArgument<string> Result { get; set; } = new();

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var parser = new TemplateParser(TemplateStep.Files(context));
        var nodes = parser.ParseFile(TemplateFile.Get(context) ?? "");
        Result?.Set(context, TemplateStep.Render(context, Name, parser, nodes, Data, Culture, EncodeHtml, Strict));
    }
}
