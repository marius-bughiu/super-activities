using Super.Shared;

namespace Super.Governance.Activities;

// SUPER-SEC-005. Commands, scripts and programs that the workflow assembles at run time.
internal static class DynamicCommands
{
    internal static readonly (string Type, string[] Names)[] Inputs =
    [
        ("UiPath.Core.Activities.InvokePowerShell`1", ["Command text"]),
        ("UiPath.Core.Activities.ExecutePowerShell", ["Command text"]),
        ("UiPath.Core.Activities.StartProcess", ["File name"]),
        ("UiPath.Core.Activities.StartProcess", ["Arguments"]),
        ("UiPath.Core.Activities.OpenApplication", ["File name"]),
        ("UiPath.Core.Activities.OpenApplication", ["Arguments"]),
        ("UiPath.Python.Activities.RunScript", ["Code"]),
        ("UiPath.Python.Activities.LoadScript", ["Code"]),
    ];

    internal static IEnumerable<Finding> Inspect(WorkflowScan scan, RuleSettings settings)
    {
        foreach (var activity in scan.Activities)
        {
            foreach (var (type, names) in Inputs)
                if (AnalyzerModels.TypeName(activity) == type && WorkflowScan.Member(activity, names) is { } input
                    && scan.Trace(activity, input.Model, constants: true).First().IsDynamic)
                    yield return new($"{input.Path} is not a literal value.", activity, input.Model);

            // Invoke Code always stores literal source. Look for commands that the code assembles.
            if (scan.ReadCode(activity) is { } code && ProcessCode.Find(code) is { } call)
                yield return new($"the code passes values that are not literal to {call}.", activity, WorkflowScan.Member(activity, "Code")?.Model);
        }
    }
}
