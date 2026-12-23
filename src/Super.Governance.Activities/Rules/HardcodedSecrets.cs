using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// SUPER-SEC-001. Reads all text that ships in the workflow: properties, defaults, code and
// annotations. Disabled activities count too, because the published package contains them.
internal static class HardcodedSecrets
{
    internal static IEnumerable<Finding> Inspect(WorkflowScan scan, RuleSettings settings)
    {
        foreach (var (variable, activity) in scan.Variables)
            foreach (string kind in Kinds(scan.ReadDefault(variable), variable.DisplayName, variable, settings.Scanner))
                yield return new($"hardcoded {kind} in the default value of {variable.DisplayName}.", activity, variable);

        foreach (var activity in scan.AllActivities)
        {
            foreach (string kind in settings.Scanner.Find(activity.AnnotationText ?? ""))
                yield return new($"hardcoded {kind} in the annotation.", activity);
            // Assign stores a value under the name of its target.
            string? target = scan.AssignmentTarget(activity);
            foreach (var member in WorkflowScan.Members(activity))
            {
                // Images of UI targets are long and never hold text.
                if (member.Name.EndsWith("Base64", StringComparison.Ordinal))
                    continue;
                foreach (string kind in Kinds(scan.ReadMember(activity, member.Model), target ?? member.Name, member.Model, settings.Scanner))
                    yield return new($"hardcoded {kind} in {member.Path}.", activity, member.Model);
            }
        }
    }

    private static IEnumerable<string> Kinds(Expression value, string name, IMemberModel member, SecretScanner scanner)
    {
        // "Is password" is a switch, whatever its name says.
        bool text = WorkflowScan.TypeName(member.Type) is "" or "System.String" or "System.Object";
        return value.Literals.SelectMany(literal => scanner.Find(literal.Text, literal.Name ?? (literal.IsValue && text ? name : null)))
            .Concat(value.Comments.SelectMany(comment => scanner.Find(comment))).Distinct();
    }
}
