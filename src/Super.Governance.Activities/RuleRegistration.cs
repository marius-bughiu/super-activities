using System.Diagnostics;
using UiPath.Studio.Activities.Api.Analyzer;
using UiPath.Studio.Activities.Api.Analyzer.Rules;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// Message names the place and the problem. It never contains a detected value.
internal readonly record struct Finding(string Message, IActivityModel? Activity = null, IMemberModel? Member = null);

// Path is relative to the project. Item is a key, cell or line inside the file.
internal readonly record struct FileFinding(string Message, string Path, string Item);

// Registers rules and turns their findings into results that Studio and the CLI can locate.
internal static class RuleRegistration
{
    private const string Documentation = "https://github.com/marius-bughiu/super-activities/blob/main/docs/security-rules.md#";

    internal static void AddWorkflowRule(this IAnalyzerConfigurationService service, string id, string name, TraceLevel level,
        string recommendation, Func<WorkflowScan, RuleSettings, IEnumerable<Finding>> inspect, params string[] parameters) =>
        service.Add<IWorkflowModel>(id, name, level, recommendation, parameters, (workflow, settings) =>
            inspect(new(workflow), settings).DistinctBy(finding => (finding.Activity, finding.Message))
                .Where(finding => !settings.IsSuppressed(workflow.RelativePath ?? "", finding.Activity?.DisplayName ?? ""))
                .Select(finding => Locate(finding, settings)));

    internal static void AddProjectRule(this IAnalyzerConfigurationService service, string id, string name, TraceLevel level,
        string recommendation, Func<IProjectModel, RuleSettings, IEnumerable<FileFinding>> inspect, params string[] parameters) =>
        service.Add<IProjectModel>(id, name, level, recommendation, parameters, (project, settings) =>
            inspect(project, settings).Where(finding => !settings.IsSuppressed(finding.Path, finding.Item))
                .Select(finding => new ActivityMessage
                {
                    Message = $"{Safe(finding.Path, settings, "A file with a credential in its name")}: {Safe(finding.Message, settings)}"
                }));

    private static void Add<T>(this IAnalyzerConfigurationService service, string id, string name, TraceLevel level,
        string recommendation, string[] parameters, Func<T, RuleSettings, IEnumerable<ActivityMessage>> inspect)
        where T : class, IInspectionObject
    {
        var rule = new Rule<T>(name, id, (model, current) => Inspect(model, current, inspect))
        {
            DefaultErrorLevel = level,
            RecommendationMessage = recommendation,
            DocumentationLink = Documentation + id.ToLowerInvariant(),
        };
        foreach (string key in parameters.Append(RuleSettings.Suppressions))
            rule.Parameters.Add(key, RuleSettings.Define(key));
        service.AddRule(rule);
    }

    private static InspectionResult Inspect<T>(T model, Rule rule, Func<T, RuleSettings, IEnumerable<ActivityMessage>> inspect)
    {
        var messages = new List<ActivityMessage>();
        try
        {
            foreach (var message in inspect(model, new(rule)))
                messages.Add(message);
        }
        catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            // Studio logs the text of an exception that leaves a rule. A regex timeout quotes
            // its input there. Report the type alone and keep an incomplete check visible.
            string rest = model is IProjectModel ? "the project files" : "this workflow";
            messages.Add(new() { Message = $"{rule.Id} could not finish ({error.GetType().Name}). Check {rest} yourself." });
        }
        var result = new InspectionResult
        {
            HasErrors = messages.Count > 0,
            RecommendationMessage = rule.RecommendationMessage,
            DocumentationLink = rule.DocumentationLink,
            ErrorLevel = rule.ErrorLevel,
        };
        // Studio can open an activity but not a file, so a project finding only has text.
        if (model is IProjectModel)
            result.Messages = messages.Select(message => message.Message).ToArray();
        else
            result.InspectionMessages = messages.ToArray<InspectionMessage>();
        return result;
    }

    private static ActivityMessage Locate(Finding finding, RuleSettings settings)
    {
        string? name = finding.Activity?.DisplayName;
        if (string.IsNullOrWhiteSpace(name) || settings.Scanner.Find(name).Count > 0)
            name = null;
        string message = Safe(finding.Message, settings);
        return new()
        {
            Message = name is null ? message : $"\"{name}\": {message}",
            ActivityId = finding.Activity?.Id,
            ActivityDisplayName = name,
            SourceMember = finding.Member,
        };
    }

    // A name can contain a pasted token too. Studio, the CLI and the package all keep results.
    private static string Safe(string text, RuleSettings settings,
        string hidden = "A name in this finding looks like a credential and is not shown.") =>
        settings.Scanner.Find(text).Count == 0 ? text : hidden;
}
