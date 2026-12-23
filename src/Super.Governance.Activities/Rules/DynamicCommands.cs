using Super.Shared;

namespace Super.Governance.Activities;

// SUPER-SEC-005. Commands, scripts and programs that the workflow assembles at run time.
internal static class DynamicCommands
{
    private static readonly (string Type, string[] Names)[] Inputs =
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
                    && scan.Trace(input.Model, constants: true).First().IsDynamic)
                    yield return new($"{input.Path} is not a literal value.", activity, input.Model);

            // Invoke Code always stores literal source. Look for commands that the code assembles.
            if (scan.ReadCode(activity) is { } code)
                for (int i = 0; i < code.Tokens.Count; i++)
                    if (IsCommand(code, i) && Enumerable.Range(i + 2, code.After(i + 1) - i - 2).Any(code.IsReference))
                    {
                        yield return new($"the code passes values that are not literal to {code.Tokens[i].Value}.", activity,
                            WorkflowScan.Member(activity, "Code")?.Model);
                        break;
                    }
        }
    }

    private static bool IsCommand(Expression code, int index) => code.At(index + 1).Is("(")
        && code.Tokens[index] is { Kind: TokenKind.Word } word
        && (word.Value is "ProcessStartInfo" or "Shell" or "AddScript"
            || word is { Value: "Start", Member: true } && code.At(index - 2).Value == "Process");
}
