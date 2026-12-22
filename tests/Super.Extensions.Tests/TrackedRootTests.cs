using System.Activities;
using System.Activities.Statements;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class TrackedRootTests : IDisposable
{
    public TrackedRootTests() => SuperExtensions.Clear();
    public void Dispose() => SuperExtensions.Clear();

    [Fact]
    public void OnlyTheTrackedDefinitionIsRootOnEntryAndExit()
    {
        var records = new List<ExtensionExecutionContext>();
        SuperExtensions.Register(new Recorder(records));

        // Give the tracked root a non-default ID. Its child has the same type and display name.
        var child = new Sequence();
        var tracked = new Sequence { Activities = { child } };
        var outer = new Sequence { Activities = { tracked } };
        new WorkflowInvoker(outer).UseSuperExtensions(tracked).Invoke();

        Assert.NotEqual("1", tracked.Id);
        Assert.Equal(
            new[] { (tracked.Id, "Executing", true), (child.Id, "Executing", false),
                    (child.Id, "Closed", false), (tracked.Id, "Closed", true) },
            records.Select(c => (c.Activity.Id, c.State, c.IsRoot)));
    }

    private sealed class Recorder(List<ExtensionExecutionContext> records) : IActivityExtension
    {
        public string Name => nameof(Recorder);
        public Type DeclaringType => typeof(Recorder);
        public string XmlNamespace => "urn:tests";
        public bool AppliesTo(Activity activity) => activity is Sequence;
        public IReadOnlyList<ExtensionPropertyDefinition> Properties => [];
        public void OnBeforeExecute(ExtensionExecutionContext context) => records.Add(context);
        public void OnAfterExecute(ExtensionExecutionContext context) => records.Add(context);
    }
}
