namespace Super.Governance.Activities;

// SUPER-SEC-008. ST-SEC-009 covers SecureString variables and arguments in activity expressions.
// This rule adds Invoke Code, credential objects and values whose type the workflow hides.
internal static class SecureStringConversion
{
    internal static IEnumerable<Finding> Inspect(WorkflowScan scan, RuleSettings settings)
    {
        var credentials = new CredentialText(scan, settings.Scanner);
        foreach (var (variable, activity) in scan.Variables)
            if (credentials.Conversions(scan.ReadDefault(activity, variable), skipDeclared: true).Any())
                yield return new($"the default value of {variable.DisplayName} reads a protected password as plain text.", activity, variable);
        foreach (var activity in scan.Activities)
        {
            bool code = scan.ReadCode(activity) is not null;
            foreach (var member in WorkflowScan.Members(activity))
                if (credentials.Conversions(scan.ReadMember(activity, member.Model), skipDeclared: !(code && WorkflowScan.SameName(member.Name, "Code"))).Any())
                    yield return new($"{member.Path} reads a protected password as plain text.", activity, member.Model);
        }
    }
}
