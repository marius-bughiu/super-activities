using System.Activities;
using System.Activities.Tracking;
using System.Reflection;
using System.Runtime.Loader;
using InvoiceProcess;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using UiPath.Activities.Api.Base;
using UiPath.CodedWorkflows;
using UiPath.CodedWorkflows.Utils;
using UiPath.Robot.Activities.Api;
using Xunit;
using Names = Super.Extensions.TelemetryConventions;

namespace InvoiceProcess
{
    // The half that Studio generates, without its service properties.
    public partial class CodedWorkflow : CodedWorkflowBase { }
}

namespace Super.Extensions.Tests
{
    /// <summary>
    /// Compiles samples/coded-workflow against the UiPath.CodedWorkflows version of each test target and runs it
    /// with UiPath's own helpers. The proxies stand in for the Robot, so this is no evidence for a real one.
    /// </summary>
    public sealed class CodedWorkflowTests
    {
        [Fact]
        public void ASuccessfulCodedWorkflowReportsItsRunAndItsSteps()
        {
            var (events, sink, _) = Run(["10.5", "abc", "2"], out var id, out var error);

            Assert.Null(error);
            Assert.Equal("run started", events.Log[0]);
            Assert.Equal("run Closed", events.Log[^1]);
            Assert.Equal("PostInvoices.cs", events.Contexts[0].Activity.Name);
            Assert.All(events.Contexts, item => Assert.Equal(id, item.WorkflowInstanceId));
            Assert.Equal(3, events.Contexts.Count(item => item is { State: "Closed", Activity.Name: "Post invoice", Duration: not null }));
            Assert.Equal(events.Started("Post invoices").Activity.InstanceId,
                events.Contexts.First(item => item.Activity.Name == "Post invoice").Scope!.InstanceId);
            Assert.True(Assert.Single(events.Faults).Handled);
            var record = Assert.Single(sink.Records);
            Assert.Equal(("InvoicesPosted", "12.5", "1"), (record.Name, record.Properties["Total"], record.Properties["Rejected"]));
            Assert.Equal(id.ToString("D"), record.Properties[Names.WorkflowInstanceId]);
        }

        [Fact]
        public void AFailedCodedWorkflowReportsItsExceptionAndStillFails()
        {
            var (events, _, _) = Run(["abc"], out _, out var error);

            Assert.Equal("No invoice was posted.", Assert.IsType<InvalidOperationException>(error).Message);
            Assert.Equal("run Faulted", events.Log[^1]);
            var fault = events.Faults.Single(item => !item.Handled);
            Assert.Equal(("Check the result", typeof(InvalidOperationException).FullName, "No invoice was posted."),
                (fault.FaultSource.Name, fault.Exception.TypeName, fault.Exception.Message));
        }

        [Fact]
        public void TheRobotReceivesTheStartupLineAndTheSummary()
        {
            var robot = Run(["1"], out _, out _).Robot;
            Assert.Contains(robot.Messages, line => line.Contains("path=Code binding=initial status=Attached"));
            Assert.Contains(robot.Messages, line => line.Contains("Super run summary"));
        }

        [Fact]
        public void TheSampleRunsAgainstTheExpectedApi()
        {
            var version = typeof(CodedWorkflowBase).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
            Assert.StartsWith(Environment.Version.Major == 8 ? "24.10." : "26.10.", version);
        }

        private static (SuperCodeTests.Recorder Events, SuperCodeTests.Sink Sink, RecordingExecutorRuntime Robot) Run(
            string[] amounts, out Guid id, out Exception? error)
        {
            var host = new Host(amounts);
            var runtime = DispatchProxy.Create<IExecutorRuntime, CodedRobot>();
            var invoker = new WorkflowInvoker(host);
            invoker.Extensions.Add(runtime);
            invoker.Extensions.Add(DispatchProxy.Create(WorkflowRuntime.Value, typeof(CodedRobot)));
            SuperCodeTests.Recorder events = new();
            SuperCodeTests.Sink sink = new();
            SuperExtensions.Clear();
            try
            {
                SuperExtensions.Register(events);
                SuperExtensions.Register(sink);
                error = Record.Exception(() => { invoker.Invoke(TimeSpan.FromSeconds(20)); });
            }
            finally { SuperExtensions.Clear(); }
            id = host.InstanceId;
            Assert.Null(SuperCode.Current);
            return (events, sink, (RecordingExecutorRuntime)(object)runtime);
        }

        // UiPath's helper asks the host for this interface. The Robot supplies its assembly, and the package on the
        // feed has no license. A stand-in with the members that the helper uses is enough here.
        private static readonly Lazy<Type> WorkflowRuntime = new(() =>
        {
            const string name = "UiPath.Activities.Contracts";
            var source = CSharpSyntaxTree.ParseText(
                $$"""
                namespace {{name}}
                {
                    public interface ICrossWorkflowProperties
                    {
                        System.Collections.Generic.IDictionary<string, object> GetAll(System.Activities.ActivityContext context);
                    }
                    public interface IWorkflowRuntime
                    {
                        ICrossWorkflowProperties CrossWorkflowProperties { get; }
                        bool HasFeature(string featureName);
                    }
                }
                """);
            var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                .Select(path => MetadataReference.CreateFromFile(path));
            using var image = new MemoryStream();
            Assert.True(CSharpCompilation.Create(name, [source], references,
                new(OutputKind.DynamicallyLinkedLibrary)).Emit(image).Success);
            image.Position = 0;
            var assembly = AssemblyLoadContext.Default.LoadFromStream(image);
            AssemblyLoadContext.Default.Resolving += (_, wanted) => wanted.Name == name ? assembly : null;
            return assembly.GetType(name + ".IWorkflowRuntime")!;
        });

        // The shape of the activity that Studio generates around a coded workflow.
        private sealed class Host(string[] amounts) : CodeActivity
        {
            internal Guid InstanceId { get; private set; }

            protected override void Execute(CodeActivityContext context)
            {
                InstanceId = context.WorkflowInstanceId;
                var workflow = new PostInvoices();
                CodedWorkflowHelper.Initialize(workflow, context);
                const string path = "PostInvoices.cs";
                CodedWorkflowHelper.RunWithExceptionHandling(
                    () => workflow.Before(new BeforeRunContext { RelativeFilePath = path }),
                    () => new Dictionary<string, object> { ["Output"] = workflow.Execute(amounts) },
                    (exception, _) => workflow.After(new AfterRunContext { RelativeFilePath = path, Exception = exception }));
            }
        }

        /// <summary>UiPath's helper reads services from the executor that the workflow recorder leaves out.</summary>
        public class CodedRobot : RecordingExecutorRuntime
        {
            protected override object? Invoke(MethodInfo? method, object?[]? args) =>
                method?.Name == "get_" + nameof(IExecutorRuntime.AccessProvider)
                    ? DispatchProxy.Create<IAccessProvider, CodedRobot>() : base.Invoke(method, args);
        }
    }
}
