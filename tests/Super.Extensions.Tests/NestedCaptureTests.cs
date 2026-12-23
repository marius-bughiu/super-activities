using System.Activities;
using System.Activities.Expressions;
using System.Activities.Statements;
using System.Reflection;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class NestedCaptureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrivateAndProjectExclusionsCoverNestedOperandsAndResults(bool outputs)
    {
        var folder = Directory.CreateTempSubdirectory("super-nested-");
        try
        {
            // The profile inspects the tree before initialization. The Robot's project
            // then replaces the default Private:* pattern with its own exclusion.
            File.WriteAllText(Path.Combine(folder.FullName, "project.json"),
                """{"runtimeOptions":{"excludedLoggedData":["Restricted *"]}}""");
            var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
            var robot = (RecordingExecutorRuntime)runtime;
            robot.JobInformation = FakeJobInformation.Create(folder.FullName);
            robot.Settings = new DictionarySettingsReader(new() { [SuperExtensionsSettingKeys.CaptureOutputArguments] = outputs });
            var root = new Sequence
            {
                Activities =
                {
                    new SuperInitialize(),
                    Step("Private flag", "hidden-flag", isPrivate: true),
                    Step("Restricted name", "hidden-pattern"),
                    Step("Private: public control", "ordinary")
                }
            };
            var observer = new Observer();
            var job = new WorkflowInvoker(root).UseSuperExtensions(root, [observer], captureArguments: true);
            job.Extensions.Add(runtime);
            job.Invoke(TimeSpan.FromSeconds(15));

            var calls = observer.Calls;
            Assert.DoesNotContain(calls.SelectMany(call => call.Arguments.Values),
                value => value is "hidden-flag" or "hidden-pattern");
            foreach (string owner in new[] { "Private flag", "Restricted name" })
            foreach (string prefix in new[] { "", "Outer ", "Inner " })
            {
                var matching = calls.Where(call => call.Activity.Name == prefix + owner).ToArray();
                Assert.NotEmpty(matching);
                Assert.All(matching, call => Assert.Empty(call.Arguments));
            }
            Assert.Contains(calls, call => call.Activity.Name == "Inner Private: public control" &&
                call.Arguments.TryGetValue("Operand", out var value) && value is "ordinary");
            Assert.Equal(outputs, calls.Any(call => call.Activity.Name == "Private: public control" &&
                call.Arguments.TryGetValue("Fetched", out var output) && output is "fetched"));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void PrivateContainerProtectsScheduledStepsWithoutSuppressingSiblings()
    {
        var root = new Sequence
        {
            Activities =
            {
                new Container
                {
                    Private = true,
                    Body = new Sequence { Activities = { Step("Inside", "hidden") } }
                },
                Step("Outside", "visible")
            }
        };
        var observer = new Observer();
        new WorkflowInvoker(root).UseSuperExtensions(root, [observer], captureArguments: true)
            .Invoke(TimeSpan.FromSeconds(15));

        var inner = observer.Calls.Where(c => c.Activity.Name.EndsWith("Inside", StringComparison.Ordinal));
        Assert.NotEmpty(inner);
        Assert.All(inner, call => Assert.Empty(call.Arguments));
        Assert.Contains(observer.Calls, call => call.Activity.Name == "Inner Outside" &&
            call.Arguments.TryGetValue("Operand", out var value) && value is "visible");
    }

    private sealed class Container : NativeActivity
    {
        public bool Private { get; set; }
        public Activity Body { get; set; } = null!;
        protected override void Execute(NativeActivityContext context) => context.ScheduleActivity(Body);
    }

    [Fact]
    public void PrivateOwnerAlsoProtectsAnExpressionFaultWithCaptureOff()
    {
        var expression = new Cast<object, string> { Operand = new InArgument<object>(_ => new object()) };
        var root = new Sequence
        {
            Activities = { new Probe { Private = true, Message = new InArgument<string>(expression) } }
        };
        var observer = new Observer();
        var job = new WorkflowInvoker(root).UseSuperExtensions(root, [observer]);
        Assert.Throws<InvalidCastException>(() => job.Invoke(TimeSpan.FromSeconds(15)));
        var fault = Assert.Single(observer.Faults);
        Assert.Equal(expression.Id, fault.FaultSource.Id);
        Assert.Null(fault.Exception.Message);
    }

    private static Probe Step(string name, string text, bool isPrivate = false)
    {
        // Expression display names are independent of their owner's exclusion.
        var inner = new Cast<string, object> { DisplayName = "Inner " + name, Operand = text };
        var outer = new Cast<object, string> { DisplayName = "Outer " + name, Operand = new InArgument<object> { Expression = inner } };
        return new Probe { DisplayName = name, Private = isPrivate, Message = new InArgument<string>(outer) };
    }

    private sealed class Observer : IWorkflowEventExtension
    {
        public string Name => "Nested capture observer";
        public bool AppliesTo(Activity activity) => true;
        public bool CapturesArguments => true;
        public WorkflowEvents Subscriptions => WorkflowEvents.Faults;
        internal List<ExtensionExecutionContext> Calls { get; } = new();
        internal List<ActivityFaultEvent> Faults { get; } = new();
        public void OnActivityStarted(ExtensionExecutionContext context) => Calls.Add(context);
        public void OnActivityClosed(ExtensionExecutionContext context) => Calls.Add(context);
        public void OnActivityFaulted(ActivityFaultEvent context) => Faults.Add(context);
    }
}
