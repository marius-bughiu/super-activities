using System.Activities;
using Super.Extensions;
using Xunit;
using static Super.Mcp.Activities.Tests.Make;

namespace Super.Mcp.Activities.Tests;

/// <summary>What a scope hides from telemetry, and what it leaves to the rules of the project.</summary>
public sealed class CaptureTests
{
    [Theory, InlineData("Use the server", true), InlineData("Private: use the server", false)]
    public async Task TheBodyFollowsTheRulesOfTheProjectAndTheInputsOfTheScopeStayPrivate(string name, bool visible)
    {
        using var server = Server.With(["MODE"], "--option", "synthetic-argument");
        var scope = server.Scope(new CallMcpTool { Tool = "echo", ArgumentsJson = """{"message":"synthetic-message"}""" }, new Order { OrderId = "4711" });
        scope.DisplayName = name;
        scope.EnvironmentVariables = In(new Dictionary<string, string> { ["MODE"] = "synthetic-mode" });
        scope.ServerName = "synthetic-name";
        var observer = new Observer();
        await new Job(scope, server.Allow("echo"), new() { [SuperExtensionsSettingKeys.CaptureOutputArguments] = "true" }, observer: observer).Succeeds();
        Assert.Equal(visible ? ["4711"] : [], observer.Values(nameof(Order)).Distinct());
        Assert.Contains(nameof(McpClientScope), observer.Seen.Select(item => item.Type));
        Assert.All(observer.Seen, item => Assert.DoesNotContain("synthetic", item.Value));
    }

    [Theory, InlineData("Use the server", true), InlineData("Private: use the server", false)]
    public async Task AFaultInTheBodyKeepsItsMessage(string name, bool visible)
    {
        using var server = Server.Stdio();
        var scope = server.Scope(Step(() => throw new InvalidOperationException("No such order")));
        scope.DisplayName = name;
        var observer = new Observer();
        await new Job(scope, server.Allow(), observer: observer).Fails<InvalidOperationException>();
        // The step reports the message. The scope only passes the exception on, and cannot tell whose text it is.
        Assert.Equal([visible ? "No such order" : null, null], observer.Faults.Select(fault => fault.Exception.Message));
    }

    [Fact]
    public async Task ACallHasNoPreview()
    {
        using var server = Server.Stdio();
        var job = new Job(server.Scope(new CallMcpTool { Tool = "echo", ArgumentsJson = """{"message":"Dana Example"}""" }), server.Allow("echo"),
            new() { [SuperExtensionsSettingKeys.AiPreviews] = "true" });
        await job.Succeeds();
        var record = Assert.Single(job.Records).GetRawText();
        Assert.Contains("input_hash", record);
        Assert.DoesNotContain("_preview", record);
    }

    private sealed class Order : CodeActivity
    {
        public InArgument<string> OrderId { get; set; } = new();
        protected override void Execute(CodeActivityContext context) { }
    }

    internal sealed class Observer : IWorkflowEventExtension
    {
        internal List<(string Type, string Value)> Seen { get; } = [];
        internal List<ActivityFaultEvent> Faults { get; } = [];
        internal IEnumerable<string> Values(string type) => Seen.Where(item => item.Type == type && item.Value.Length > 0).Select(item => item.Value);
        public string Name => nameof(Observer);
        public bool CapturesArguments => true;
        public WorkflowEvents Subscriptions => WorkflowEvents.Faults;
        public bool AppliesTo(Activity activity) => true;
        public void OnActivityStarted(ExtensionExecutionContext context) => Add(context);
        public void OnActivityClosed(ExtensionExecutionContext context) => Add(context);
        public void OnActivityFaulted(ActivityFaultEvent context) => Faults.Add(context);

        private void Add(ExtensionExecutionContext context)
        {
            // The type name without its namespace and generic part.
            var type = context.Activity.TypeName.Split('.', '+', '`')[^1];
            Seen.Add((type, string.Join("|", context.Arguments.Select(item => item.Value))));
        }
    }
}
