using System.Activities;
using System.Activities.Validation;
using System.ComponentModel;

namespace Super.Activities;

/// <summary>Finds the syntax errors of a template and of all files that it includes. Needs no data.</summary>
[DisplayName("Validate Template")]
[Description("Finds the syntax errors of a template with their line and column. Also checks every included file.")]
public sealed class ValidateTemplate : CodeActivity
{
    internal const string TemplateDescription = "Text to check. Leave it empty to check Template File instead.";
    internal const string TemplateFileDescription = "Path of a UTF-8 file in the project folder to check. Its included files are checked too.";
    internal const string IsValidDescription = "True if no problem was found.";
    internal const string ErrorsDescription = "Every problem with its file, line, column and message, or an empty array. The search ends after about 50 problems.";
    private const string OneSource = "Validate Template needs either Template or Template File.";

    /// <summary>Creates a step that returns the problems of a template.</summary>
    public ValidateTemplate() => DisplayName = "Validate Template";

    /// <summary>The template to check. It cannot include files.</summary>
    [Description(TemplateDescription)]
    public InArgument<string> Template { get; set; } = new();

    /// <summary>Path of the template to check, relative to the project folder.</summary>
    [Description(TemplateFileDescription)]
    public InArgument<string> TemplateFile { get; set; } = new();

    /// <summary>Whether the template has no problem.</summary>
    [Description(IsValidDescription)]
    public OutArgument<bool> IsValid { get; set; } = new();

    /// <summary>The problems, or an empty array.</summary>
    [Description(ErrorsDescription)]
    public OutArgument<TemplateError[]> Errors { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(CodeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        if (Template?.Expression is null == TemplateFile?.Expression is null) metadata.AddValidationError(new ValidationError(OneSource));
    }

    /// <inheritdoc />
    protected override void Execute(CodeActivityContext context)
    {
        var (text, file) = (Template?.Get(context), TemplateFile?.Get(context));
        var useFile = !string.IsNullOrEmpty(file);
        if (useFile ? !string.IsNullOrEmpty(text) : text == null) throw new ArgumentException(OneSource);
        var parser = new TemplateParser(useFile ? TemplateStep.Files(context) : null);
        if (useFile) parser.ParseFile(file!);
        else parser.ParseText(text!);
        IsValid?.Set(context, parser.Errors.Count == 0);
        Errors?.Set(context, parser.Errors.ToArray());
    }
}
