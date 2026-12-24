using Super.Shared;

namespace Super.Governance.Activities;

// SUPER-SEC-006. Logs keep what they receive, and Private does not cover explicit log activities.
internal static class CredentialLogging
{
    internal static IEnumerable<Finding> Inspect(WorkflowScan scan, RuleSettings settings)
    {
        var credentials = new CredentialText(scan, settings.Scanner);
        foreach (var activity in scan.Activities)
        {
            if (AnalyzerModels.TypeName(activity) is not ("UiPath.Core.Activities.LogMessage"
                or "UiPath.Core.Activities.AddLogFields" or "System.Activities.Statements.WriteLine"))
                continue;
            foreach (var member in WorkflowScan.Members(activity))
                if (credentials.Find(scan.ReadMember(activity, member.Model)) is { } source)
                    yield return new($"{member.Path} logs {source} as plain text.", activity, member.Model);
        }
    }
}
