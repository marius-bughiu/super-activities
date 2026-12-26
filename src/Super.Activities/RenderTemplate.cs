using System.Activities;
using System.ComponentModel;

namespace Super.Activities;

/// <summary>Fills a template with data. Without a culture, the same template and data give the same text on every machine.</summary>
[DisplayName("Render Template")]
[Description("Fills a text or HTML template with values, rows and conditions. Without a culture, the result is the same on every machine.")]
public sealed class RenderTemplate : CodeActivity
{
    internal const string TemplateDescription = "Text with tags such as {{Name}}, {{Amount:N2}} and {{#each Rows}}.";
    internal const string ResultDescription = "The finished text. Lines of the template end with a line feed.";
    private const string Name = "Render Template";

    /// <summary>Creates a step that encodes values for HTML and raises an error for an unknown name.</summary>
    public RenderTemplate() => DisplayName = Name;

    /// <summary>The template. It cannot include files.</summary>
    [RequiredArgument, Description(TemplateDescription)]
    public InArgument<string> Template { get; set; } = new();

    /// <summary>A dictionary, JSON object, data row, data table or list.</summary>
    [RequiredArgument, Description(TemplateStep.DataDescription)]
    public InArgument<object> Data { get; set; } = new();

    /// <summary>Culture of numbers and dates. Empty uses the invariant culture.</summary>
    [Description(TemplateStep.CultureDescription)]
    public InArgument<string> Culture { get; set; } = new();

    /// <summary>Encode values for HTML. Defaults to true.</summary>
    [Description(TemplateStep.EncodeHtmlDescription)]
    public InArgument<bool> EncodeHtml { get; set; } = true;

    /// <summary>Raise an error for a name that the data does not have. Defaults to true.</summary>
    [Description(TemplateStep.StrictDescription)]
    public InArgument<bool> Strict { get; set; } = true;

    /// <summary>The finished text.</summary>
    [Description(ResultDescription)]
    public OutArgument<string> Result { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        TemplateStep.Check(metadata, Template);
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var parser = new TemplateParser(null);
        var nodes = parser.ParseText(Template.Get(context) ?? "");
        Result?.Set(context, TemplateStep.Render(context, Name, parser, nodes, Data, Culture, EncodeHtml, Strict));
    }
}
