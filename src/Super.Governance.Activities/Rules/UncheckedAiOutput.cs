using Super.Shared;
using UiPath.Studio.Analyzer.Models;

namespace Super.Governance.Activities;

// SUPER-AI-003. The output of a model or an agent becomes part of a command, a script or a query, and nothing checks it before.
internal static class UncheckedAiOutput
{
    // These can check what they receive. The rule sees neither the code nor the other workflow.
    internal static readonly string[] Unseen =
        ["UiPath.Core.Activities.InvokeWorkflowFile", "UiPath.Core.Activities.InvokeCode"];
    private static readonly string[] Checks =
    [
        "Super.Guardrails.Activities.CheckOutputPolicy", "Super.Json.Activities.ValidateJsonSchema", "Super.Activities.ValidateDataTable",
        "UiPath.Core.Activities.IsMatch", "System.Activities.Statements.Switch`1",
    ];
    // The key of each rule is the name of the variable to check.
    private const string NamedChecks = "Super.Activities.ValidateArguments";
    private static readonly (string Type, string[] Names)[] Inputs =
    [
        .. DynamicCommands.Inputs,
        ("UiPath.Database.Activities.ExecuteQuery", ["SQL query", "Sql"]),
        ("UiPath.Database.Activities.ExecuteNonQuery", ["SQL command", "Sql"]),
    ];

    internal static IEnumerable<Finding> Inspect(WorkflowScan scan, RuleSettings settings)
    {
        ValueFlow? flow = null;
        foreach (var activity in scan.Activities)
        {
            foreach (var (type, names) in Inputs)
                if (AnalyzerModels.TypeName(activity) == type && WorkflowScan.Member(activity, names) is { } input
                    && Flow().Find(activity, scan.Read(activity, input.Model)) is { } found)
                    yield return Report(activity, input, input.Path, found);

            // The code itself is constant. Look for a command in it that receives the argument.
            if (scan.ReadCode(activity) is not { } code || ProcessCode.Find(code) is null)
                continue;
            foreach (var argument in WorkflowScan.Members(activity))
                if (argument.Model is IArgumentModel { Direction: ArgumentDirection.In or ArgumentDirection.InOut }
                    && Flow().Find(activity, scan.Read(activity, argument.Model)) is { } found && ProcessCode.Find(code, argument.Name) is { } call)
                    yield return Report(activity, argument, $"{call} in the code", found);
        }

        ValueFlow Flow() => flow ??= new(scan, activity => AiSteps.WritesText(scan, activity), activity => Checked(scan, activity), inline: true);
    }

    private static Finding Report(IActivityModel activity, ActivityMember member, string use, (IActivityModel Source, string Variable) found) =>
        new($"{use} uses {found.Variable}, which holds output of the AI step \"{found.Source.DisplayName}\". The workflow does not check it.", activity, member.Model);

    // Conditions, checks and assignments to a Boolean.
    private static IEnumerable<Expression> Checked(WorkflowScan scan, IActivityModel activity)
    {
        string type = AnalyzerModels.TypeName(activity);
        bool all = Checks.Contains(type) || Unseen.Contains(type) && (scan.ReadCode(activity) is not { } code || ProcessCode.Find(code) is null);
        foreach (var member in WorkflowScan.Members(activity))
            if (type == NamedChecks && member.Model is IArgumentModel { Direction: not ArgumentDirection.Out })
                yield return scan.ReadName(activity, member.Name);
            else if (scan.IsTest(activity, member) || all && member.Model is IArgumentModel { Direction: not ArgumentDirection.Out })
                yield return scan.Read(activity, member.Model);
    }
}
