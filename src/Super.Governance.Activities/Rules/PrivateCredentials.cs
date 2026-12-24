using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// SUPER-SEC-007. Verbose logs include the arguments of an activity unless it is Private or its
// name matches a reserved word of the project.
internal static class PrivateCredentials
{
    internal static IEnumerable<Finding> Inspect(WorkflowScan scan, RuleSettings settings)
    {
        // Studio offers no Private option in cross-platform projects.
        if (ProjectFiles.ReadManifest(scan.Workflow.Project) is not { } project || project.IsPortable)
            yield break;
        foreach (var activity in scan.Activities)
        {
            if (CredentialActivities.IsPrivate(activity)
                || project.ExcludedLoggedData.Any(pattern => RuleSettings.Matches(pattern, activity.DisplayName ?? "")))
                continue;
            if (CredentialActivities.IsCredential(activity))
                yield return new("handles a credential and is not marked Private.", activity);
            else if (WorkflowScan.Members(activity).FirstOrDefault(member => IsPlainCredential(scan, activity, member, settings.Scanner)) is { Model: { } model } found)
                yield return new($"{(model is IArgumentModel { Direction: ArgumentDirection.Out } ? "returns" : "receives")} {found.Path} " +
                    "as plain text and is not marked Private.", activity, model);
        }
    }

    private static bool IsPlainCredential(WorkflowScan scan, IActivityModel activity, ActivityMember member, SecretScanner names) =>
        member.Model is IArgumentModel argument
        && WorkflowScan.TypeName(argument.Type) == "System.String" && names.IsCredentialName(member.Name) && !IsEmpty(scan.Read(activity, argument));

    private static bool IsEmpty(Expression value)
    {
        int last = value.Tokens.Count - 1;
        return last < 0
            || last == 0 && (value.IsNothing(0) || value.At(0) is { Kind: TokenKind.Text, Value: "" } || !value.CSharp && value.IsWord(0, "vbNullString"))
            || value.IsWord(last, "Empty") && value.IsWord(last - 2, "String", "string") && value.Start(last + 1) == 0;
    }
}
