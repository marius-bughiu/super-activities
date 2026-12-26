using System.Activities;
using System.Activities.Expressions;
using System.Activities.Validation;
using System.Runtime.CompilerServices;
using UiPath.Robot.Activities.Api;
using ActivityContext = System.Activities.ActivityContext;

namespace Super.Activities;

/// <summary>What the template activities have in common.</summary>
internal static class TemplateStep
{
    internal const string DataDescription = "Dictionary, JSON object, data row, data table or list whose values the template can use. A template never reads the properties or methods of other objects.";
    internal const string CultureDescription = "Culture for numbers and dates, such as de-DE. Empty uses the invariant culture and writes dates as 2026-12-31 08:30:00.";
    internal const string EncodeHtmlDescription = "Encode the characters <, >, &, \" and ' in values. A tag with three braces writes one value without encoding. Turn this off only for plain text.";
    internal const string StrictDescription = "Raise an error if the data has no value with a name from the template. Turn this off to leave the place empty instead.";

    /// <summary>Shows the problems of a template in Studio if its text is already known there.</summary>
    internal static void Check(CodeActivityMetadata metadata, InArgument<string>? template)
    {
        if (template?.Expression is not Literal<string> { Value: { } text }) return;
        var parser = new TemplateParser(null);
        parser.ParseText(text);
        foreach (var error in parser.Errors) metadata.AddValidationError(new ValidationError(error.ToString(), isWarning: false, "Template"));
    }

    internal static string Render(CodeActivityContext context, string activity, TemplateParser parser, IReadOnlyList<TemplateNode> nodes,
        InArgument<object>? data, InArgument<string>? culture, InArgument<bool>? encodeHtml, InArgument<bool>? strict)
    {
        var chosen = StepSettings.Culture(context, culture, out var mistake);
        if (mistake != null) throw new ArgumentException($"{activity} has invalid settings.{Environment.NewLine}{mistake}");
        if (parser.Errors.Count > 0) throw new TemplateException(activity, parser.Errors);
        return new TemplateRenderer(activity, chosen, StepSettings.IsOn(context, strict), StepSettings.IsOn(context, encodeHtml)).Render(nodes, data?.Get(context));
    }

    /// <summary>The files of the project that runs. The Robot also makes its folder the current one.</summary>
    internal static TemplateFiles Files(ActivityContext context)
    {
        string? folder = null;
        try { folder = ProjectDirectory(context); }
        catch { /* An older Robot does not have this information. */ }
        return new(string.IsNullOrWhiteSpace(folder) ? Environment.CurrentDirectory : folder);
    }

    // A member that an older Robot lacks fails when this method is compiled, so the caller can catch it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? ProjectDirectory(ActivityContext context) =>
        context.GetExtension<IExecutorRuntime>() is { } runtime && runtime.HasFeature(ExecutorFeatureKeys.RunningJobInformationV7)
            ? runtime.RunningJobInformation.ProjectDirectory : null;
}
