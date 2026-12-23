using System.Activities;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Super.Json.Activities.Tests;

internal static class Workflow
{
    internal static IDictionary<string, object> Run(Activity activity, params (string Name, object? Value)[] inputs) =>
        WorkflowInvoker.Invoke(activity, inputs.ToDictionary(input => input.Name, input => input.Value!), TimeSpan.FromSeconds(30));

    internal static JToken Parse(string text) => JsonInput.Parse(text);

    internal static string Text(object? token) => ((JToken)token!).ToString(Formatting.None, []);
}

// Collects the arguments of a delegate or runs a callback in the middle of a workflow.
internal sealed class Callback<T>(Action<T> action) : CodeActivity
{
    public InArgument<T> Input { get; set; } = new();
    protected override void Execute(CodeActivityContext context) => action(Input.Get(context));
}
