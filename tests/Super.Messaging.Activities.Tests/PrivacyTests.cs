using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using Super.Extensions;
using Super.Extensions.Tests;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Messaging.Activities.Tests;

/// <summary>
/// Runs with Super's argument and output capture on. Nothing from a connection scope may appear. The
/// activities are renamed, because Super also leaves out everything with the default "Private:" names.
/// </summary>
public sealed class PrivacyTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("receive")]
    [InlineData("body")]
    public void PayloadsAndCredentialsNeverReachSuper(string? failure)
    {
        var broker = new FakeBroker
        {
            Before = (call, _) => call == failure
                ? Task.FromException(new IOException("synthetic-client-error")) : Task.CompletedTask
        };
        broker.Add("synthetic-payload");
        var messages = new Variable<BrokerMessage[]>("messages");
        var text = new Variable<string>("text");
        var item = new DelegateInArgument<BrokerMessage>("item");
        var headers = new Dictionary<string, string> { ["synthetic-name"] = "synthetic-value" };
        var root = new Sequence
        {
            Variables = { messages },
            Activities =
            {
                new WriteLine { Text = "public-control" },
                new FakeConnection(broker,
                    new PublishMessage
                    {
                        DisplayName = "Renamed publish",
                        Destination = "synthetic-destination", Body = new InArgument<object>(_ => "synthetic-body"),
                        Key = "synthetic-key", CorrelationId = "synthetic-correlation", MessageId = "synthetic-id",
                        Headers = new InArgument<Dictionary<string, string>>(_ => headers)
                    },
                    new ReceiveMessages { DisplayName = "Renamed receive", Source = "synthetic-source", Messages = messages },
                    // Ordinary activities inside the scope handle the payload too.
                    new ForEach<BrokerMessage>
                    {
                        Values = new InArgument<IEnumerable<BrokerMessage>>(context => messages.Get(context)),
                        Body = new ActivityAction<BrokerMessage>
                        {
                            Argument = item,
                            Handler = new Sequence
                            {
                                Variables = { text },
                                Activities =
                                {
                                    new Assign<string> { To = text, Value = new InArgument<string>(context => item.Get(context).Text) },
                                    new WriteLine { Text = text },
                                    failure == "body"
                                        ? new Throw { Exception = new InArgument<Exception>(context => new IOException(text.Get(context))) }
                                        : new AcknowledgeMessage { DisplayName = "Renamed acknowledge", Message = item }
                                }
                            }
                        }
                    })
                { DisplayName = "Renamed connection", Password = new InArgument<string>(_ => "synthetic-password") },
                // A BrokerMessage array stays readable after the scope, but logging it shows no payload.
                new Read<BrokerMessage[]>(messages, _ => { })
            }
        };
        var (error, observer) = Observe(root);
        // The type stays visible to telemetry. Super drops the message of any fault inside the scope.
        Assert.Equal(failure == null ? null : failure == "receive" ? typeof(BrokerException) : typeof(IOException), error?.GetType());
        Assert.Equal(failure == null ? [] : [new(error!.GetType().FullName!, null)], observer.Faults);
        if (failure == "receive") Assert.DoesNotContain("synthetic", error!.ToString());
        Assert.Contains("public-control", observer.Entries);
        Assert.Contains("Renamed connection", observer.Entries);
        Assert.Contains("Renamed receive", observer.Entries);
    }

    [Fact]
    public void AnActivityWithoutAConnectionKeepsItsValuesPrivateToo()
    {
        var (error, observer) = Observe(new PublishMessage
        {
            DisplayName = "Renamed publish", Destination = "synthetic-destination", Body = new InArgument<object>(_ => "synthetic-body")
        });
        Assert.IsType<InvalidOperationException>(error);
        Assert.Contains("Renamed publish", observer.Entries);
    }

    /// <summary>Runs a workflow with Super and checks everything that Super hands to an extension or to the Robot log.</summary>
    private static (Exception? Error, Observer Observer) Observe(Activity root)
    {
        var observer = new Observer();
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var settings = new RunConfiguration(inputs: new() { [SuperExtensionsSettingKeys.CaptureOutputArguments] = "true" });
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer], captureArguments: true, projectSettings: settings);
        invoker.Extensions.Add(runtime);
        var error = Record.Exception(() => invoker.Invoke(Job.Limit));
        Assert.All(observer.Entries.Concat(((RecordingExecutorRuntime)runtime).Messages),
            entry => Assert.DoesNotContain("synthetic", entry));
        return (error, observer);
    }

    private sealed class Observer : IWorkflowEventExtension
    {
        public string Name => "Capture";
        public WorkflowEvents Subscriptions => WorkflowEvents.Faults;
        public bool AppliesTo(Activity activity) => true;
        public bool CapturesArguments => true;
        public List<string> Entries { get; } = [];
        public List<ExceptionInfo> Faults { get; } = [];
        public void OnActivityStarted(ExtensionExecutionContext context) => Observe(context);
        public void OnActivityClosed(ExtensionExecutionContext context) => Observe(context);

        public void OnActivityFaulted(ActivityFaultEvent e)
        {
            Faults.Add(e.Exception);
            Entries.Add(e.Exception.Message ?? "");
        }

        private void Observe(ExtensionExecutionContext context)
        {
            Entries.Add(context.Activity.Name);
            Entries.AddRange(context.Arguments.Values.Select(value => value?.ToString() ?? ""));
        }
    }

    [Fact]
    public void EveryActivityStartsWithTheNameThatUiPathLeavesOutOfVerboseLogs()
    {
        var activities = typeof(PublishMessage).Assembly.GetExportedTypes()
            .Where(type => type.IsSubclassOf(typeof(Activity)) && !type.IsAbstract)
            .Select(type => (Activity)Activator.CreateInstance(type)!)
            .Append(new FakeConnection(new FakeBroker())).ToArray();
        Assert.Equal(7, activities.Length);
        // UiPath's default excludedLoggedData list contains "Private:*".
        Assert.All(activities, activity => Assert.StartsWith("Private: ", activity.DisplayName));
    }
}
