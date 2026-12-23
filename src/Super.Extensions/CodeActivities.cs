using System.Activities;

namespace Super.Extensions;

// Definitions that stand for code in rules, filters, events and spans. No runtime ever schedules them.
// They stay internal, because Studio lists each public activity type of a package in its toolbox.
internal abstract class CodeDefinition : CodeActivity
{
    protected CodeDefinition(string name)
    {
        // Without a name the type name is shown.
        if (!string.IsNullOrWhiteSpace(name)) DisplayName = name;
    }

    protected override void Execute(CodeActivityContext context) =>
        throw new NotSupportedException("This activity only describes code.");
}

internal sealed class CodeWorkflow(string name) : CodeDefinition(name);
internal sealed class CodeScope(string name) : CodeDefinition(name);
internal sealed class CodeStep(string name) : CodeDefinition(name);
