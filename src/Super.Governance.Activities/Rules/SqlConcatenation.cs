using System.Text.RegularExpressions;
using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// SUPER-SEC-004. A query that joins values into its text while Parameters is empty.
internal static class SqlConcatenation
{
    // Arguments of the two activities. Any other argument is an entry of Parameters, because
    // the analyzer model lists dictionary entries next to the arguments of the activity.
    private static readonly string[] Known =
    [
        "Sql", "SQL query", "SQL command", "Command type", "Provider name", "Connection string", "Connection secure string",
        "Secure connection string", "Existing connection", "ExistingDbConnection", "Timeout", "TimeoutMS", "Timeout (milliseconds)",
        "Continue on error", "Data table", "Data set", "Affected records", "Affected rows count", "Display name", "Private",
    ];

    private static readonly Regex Keyword = new(
        @"\b(?:select|insert|update|delete|merge|exec(?:ute)?|call|from|where|and|or|like|values|set|in|having|order\s+by|group\s+by|join|union|truncate|drop|alter|create)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    // A quoted or compared value breaks on an apostrophe, even if it is a constant today. A
    // constant table name is fine, because a parameter cannot replace it.
    private static readonly Regex Value = new(@"['%=<>(,]\s*(?:\0|\{\d)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    internal static IEnumerable<Finding> Inspect(WorkflowScan scan, RuleSettings settings)
    {
        foreach (var activity in scan.Activities)
        {
            if (AnalyzerModels.TypeName(activity) is not ("UiPath.Database.Activities.ExecuteQuery" or "UiPath.Database.Activities.ExecuteNonQuery")
                || WorkflowScan.Member(activity, "SQL query", "SQL command", "Sql") is not { } sql
                || WorkflowScan.Member(activity, "Command type")?.Model.DefinedExpression?.Contains("StoredProcedure", StringComparison.Ordinal) == true
                || HasParameters(activity))
                continue;
            if (Joined(constants: true).Any() || Joined(constants: false).Any(literal => Value.IsMatch(literal.Text)))
                yield return new($"{sql.Path} joins values into the text of the query, and Parameters is empty.", activity, sql.Model);

            IEnumerable<Literal> Joined(bool constants) => scan.Trace(activity, sql.Model, constants)
                .SelectMany(query => query.Literals).Where(literal => literal.Dynamic && Keyword.IsMatch(literal.Text));
        }
    }

    // The model also lists arguments without a value. They are not an entry of Parameters.
    private static bool HasParameters(IActivityModel activity) => WorkflowScan.Members(activity).Any(member =>
        member.Path != member.Name && member.Path.StartsWith("Parameters.", StringComparison.OrdinalIgnoreCase)
        || member.Model is IArgumentModel { DefinedExpression: var value } && !string.IsNullOrWhiteSpace(value)
            && !Known.Any(known => WorkflowScan.SameName(member.Name, known)));
}
