using System.Activities;
using System.Activities.Tracking;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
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

        // Revisit the decision in docs/logs.md if the public logging contracts change.
        [Fact]
        public void TheCodedLoggerAcceptsFieldsAndTheActivityLoggerTakesLevelAndText()
        {
            var log = Assert.Single(typeof(IExecutorRuntime).GetMethods(),
                method => method.Name == nameof(IExecutorRuntime.LogMessage));
            Assert.Equal(typeof(LogMessage), Assert.Single(log.GetParameters()).ParameterType);
            const BindingFlags members = BindingFlags.Public | BindingFlags.Instance;
            Assert.Empty(typeof(LogMessage).GetFields(members));
            Assert.Equal(new[] { nameof(LogMessage.EventType), nameof(LogMessage.Message) },
                typeof(LogMessage).GetProperties(members).Select(p => p.Name).Order(StringComparer.Ordinal));

            var service = typeof(UiPath.CodedWorkflows.Interfaces.IOutputLoggerService);
            Assert.NotNull(service.GetMethod("Log", [typeof(string), typeof(LogLevel), typeof(IDictionary<string, object>)]));
        }

        [Theory]
        [InlineData("coded-workflows.md", 5)]
        [InlineData("README.md", 1)]
        public void TheDocumentedCodeCompiles(string file, int expected)
        {
            var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "docs", file)).ReplaceLineEndings("\n");
            var blocks = Regex.Matches(text, "```csharp\n(.*?)```", RegexOptions.Singleline)
                .Select(match => match.Groups[1].Value)
                .Where(code => file == "coded-workflows.md" || code.Contains("SuperCode")).ToList();
            Assert.Equal(expected, blocks.Count);
            var types = string.Join("\n", blocks.Where(code => code.Contains(" class ")));
            var statements = blocks.Where(code => !code.Contains(" class ")).Select((code, i) => $"async Task Use{i}(string path) {{\n{code}}}");
            Compile("DocumentedCode",
                $$"""
                #nullable enable
                using System;
                using System.Collections.Generic;
                using System.Threading.Tasks;
                using Super.Extensions;
                using UiPath.CodedWorkflows;
                using UiPath.Robot.Activities.Api;
                namespace DocumentedCode;
                public partial class CodedWorkflow : CodedWorkflowBase { }
                {{types}}
                record Invoice(decimal Amount);
                class Usage
                {
                    static Invoice Read(string path) => new(1);
                    static Task PostAsync(Invoice invoice) => Task.CompletedTask;
                    static readonly System.Net.Http.HttpRequestMessage request = new();
                    {{string.Join("\n", statements)}}
                }
                """).Dispose();
        }

        // UiPath's asynchronous helper calls Before inside an async method if Studio generates it like this.
        // The current run is then lost before Execute starts.
        [Fact]
        public async Task AHostThatLosesTheRunNeverMovesStepsToTheCaller()
        {
            SuperCodeTests.Recorder outer = new(), inner = new();
            static async Task Call(string name, SuperCodeTests.Recorder events, Func<CodedRun, Task> execute)
            {
                CodedRun run = null!;
                await CodedWorkflowHelper.RunWithExceptionHandlingAsync(
                    async () =>
                    {
                        await Task.Yield();
                        run = CodedRun.Begin(name, extensions: [events]);
                    },
                    async () =>
                    {
                        await execute(run);
                        return new Dictionary<string, object>();
                    },
                    (exception, _) =>
                    {
                        run.Complete(exception);
                        return Task.CompletedTask;
                    });
            }

            await Call("Outer.cs", outer, _ => SuperCode.Step("Call Inner.cs", async () =>
            {
                await Call("Inner.cs", inner, run =>
                {
                    SuperCode.Step("Uncertain", () => { });
                    run.Step("Explicit", () => SuperCode.Step("Follows", () => { }));
                    return Task.CompletedTask;
                });
                SuperCode.Step("Afterwards", () => { });
            }));

            Assert.Equal(["Outer.cs", "Call Inner.cs", "Afterwards"], Names(outer));
            Assert.Equal(["Inner.cs", "Explicit", "Follows"], Names(inner));
            static IEnumerable<string> Names(SuperCodeTests.Recorder events) =>
                events.Contexts.Where(item => item.State == ActivityStates.Executing).Select(item => item.Activity.Name);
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
            using var image = Compile(name,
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
            var assembly = AssemblyLoadContext.Default.LoadFromStream(image);
            AssemblyLoadContext.Default.Resolving += (_, wanted) => wanted.Name == name ? assembly : null;
            return assembly.GetType(name + ".IWorkflowRuntime")!;
        });

        private static MemoryStream Compile(string name, string source)
        {
            var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                .Select(path => MetadataReference.CreateFromFile(path));
            var image = new MemoryStream();
            var result = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)], references,
                new(OutputKind.DynamicallyLinkedLibrary)).Emit(image);
            Assert.Empty(result.Diagnostics.Where(item => item.Severity == DiagnosticSeverity.Error));
            image.Position = 0;
            return image;
        }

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
