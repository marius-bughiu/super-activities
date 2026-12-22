using System.Activities;
using System.Activities.Statements;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class CallbackTimingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExecutingRecordCanArriveAfterTheActivityBody(bool captureArguments)
    {
        var events = new List<string>();
        var root = new Sequence { Activities = { new Probe(events) } };

        new WorkflowInvoker(root).UseSuperExtensions(root, [new Observer(events)], captureArguments).Invoke();

        Assert.Equal(new[] { "Body", "Before:Executing", "After:Closed" }, events);
    }

    private sealed class Probe(List<string> events) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => events.Add("Body");
    }

    private sealed class Observer(List<string> events) : IActivityExtension
    {
        public string Name => nameof(Observer);
        public Type DeclaringType => typeof(Observer);
        public string XmlNamespace => "urn:tests";
        public bool AppliesTo(Activity activity) => activity is Probe;
        public IReadOnlyList<ExtensionPropertyDefinition> Properties => [];

        public void OnBeforeExecute(ExtensionExecutionContext context)
        {
            events.Add("Before:" + context.State);
            throw new InvalidOperationException("The observer failed.");
        }

        public void OnAfterExecute(ExtensionExecutionContext context) => events.Add("After:" + context.State);
    }
}
