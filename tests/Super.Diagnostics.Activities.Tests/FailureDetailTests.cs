using System.Activities;
using System.Activities.Presentation.ViewState;
using System.Activities.Statements;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Diagnostics.Activities.Tests;

public sealed class FailureDetailTests : IDisposable
{
    private readonly DirectoryInfo _root = FlightFilesTests.TemporaryFolder();

    public FailureDetailTests()
    {
        Environment.SetEnvironmentVariable("SUPER_FAILURE_SNAPSHOT", "true");
        Environment.SetEnvironmentVariable("SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_DIRECTORY", _root.FullName);
        Environment.SetEnvironmentVariable("SUPER_DIAGNOSTICS_FLIGHT_RECORDER_CAPTURE_ARGUMENTS", "true");
    }

    public void Dispose()
    {
        FlightTargetTests.ClearFlightSettings();
        _root.Delete(true);
    }

    [Fact]
    public void PreservesTheInnermostFrameAndGivesTheRobotOneLocalPointer()
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var host = (RecordingExecutorRuntime)runtime;
        var job = DispatchProxy.Create<IRunningJobInformation, Job>();
        host.JobInformation = job;
        var cause = new ArgumentException("Inner error");
        var error = new InvalidOperationException("Outer error", cause);
        error.Data["note"] = "never-include-this";
        var fail = new Fail(error) { DisplayName = "Check fee", Input = "Invoice 4", Password = "private-pass" };
        WorkflowViewState.SetIdRef(fail, "Check_7");
        var root = new Sequence
        {
            DisplayName = "Entry",
            Activities =
            {
                new SuperInitialize { AdditionalEvents = WorkflowEvents.Faults | WorkflowEvents.Lifecycle },
                new Sequence { DisplayName = "Compute total", Activities = { fail } }
            }
        };
        var snapshot = Run(root, error, runtime: runtime);
        Assert.Equal(((Job)job).Id, snapshot.GetProperty("jobId"u8).GetGuid());
        var path = snapshot.GetProperty("activityPath"u8);
        Assert.Equal(new[] { "Entry", "Compute total", "Check fee" },
            path.EnumerateArray().Select(frame => frame.GetProperty("displayName"u8).GetString()));
        Assert.Equal("Check_7", path[2].GetProperty("idRef"u8).GetString());
        Assert.Equal("Main.xaml", path[2].GetProperty("workflowFile"u8).GetString());
        Assert.Equal(JsonValueKind.Null, path[2].GetProperty("workflowFileUnavailable"u8).ValueKind);
        Assert.Equal(JsonValueKind.Null, path[2].GetProperty("idRefUnavailable"u8).ValueKind);
        Assert.Equal(JsonValueKind.String, path[0].GetProperty("idRefUnavailable"u8).ValueKind);
        var causes = snapshot.GetProperty("exceptions"u8);
        Assert.Equal("Outer error", causes[0].GetProperty("message"u8).GetString());
        Assert.Equal("Inner error", causes[1].GetProperty("message"u8).GetString());
        Assert.Equal(0, causes[1].GetProperty("parent"u8).GetInt32());
        Assert.NotEmpty(causes[0].GetProperty("stack"u8).EnumerateArray());
        Assert.Equal("Invoice 4", snapshot.GetProperty("arguments"u8).GetProperty("Input"u8).GetString());
        Assert.DoesNotContain("private-pass", snapshot.GetRawText());
        Assert.DoesNotContain("never-include-this", snapshot.GetRawText());
        Assert.DoesNotContain("SecretFolder", snapshot.GetRawText());
        string line = Assert.Single(host.Messages, entry => entry.Contains("Failure snapshot "));
        Assert.Contains(Assert.Single(_root.GetFiles()).Name, line);
        Assert.DoesNotContain(_root.FullName, line);
        Assert.DoesNotContain("Outer error", line);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PrivateSourcesAndDisabledDetailSettingsProtectEveryCause(bool isPrivate)
    {
        if (!isPrivate)
        {
            Environment.SetEnvironmentVariable("SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_INCLUDE_MESSAGES", "false");
            Environment.SetEnvironmentVariable("SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_INCLUDE_STACK", "false");
        }
        var error = new InvalidOperationException("private-outer", new Exception("private-inner"));
        var snapshot = Run(new Fail(error) { Private = isPrivate }, error);
        Assert.DoesNotContain("private-", snapshot.GetRawText());
        Assert.All(snapshot.GetProperty("exceptions"u8).EnumerateArray(), cause =>
        {
            Assert.Null(cause.GetProperty("message"u8).GetString());
            Assert.Empty(cause.GetProperty("stack"u8).EnumerateArray());
        });
    }

    [Fact]
    public void SuppressedSourcesAreNotReintroducedByTheEvidenceCollector()
    {
        var error = new InvalidOperationException("hidden-cause");
        var settings = new RunConfiguration(inputs: new()
        {
            [SuperExtensionsSettingKeys.ActivityRules] = """[{"displayName":"hidden-step","level":"Off"}]"""
        });
        var snapshot = Run(new Fail(error) { DisplayName = "hidden-step" }, error, settings);
        Assert.Equal("suppressed", snapshot.GetProperty("sourceStatus"u8).GetString());
        Assert.DoesNotContain("hidden-", snapshot.GetRawText());
        Assert.Empty(snapshot.GetProperty("exceptions"u8).EnumerateArray());
    }

    [Fact]
    public void DeepStackIsBoundedWithoutSourceFileOrLineNumbers()
    {
        var error = new InvalidOperationException("chain");
        var snapshot = Run(new Deep(error), error);
        var stack = snapshot.GetProperty("exceptions"u8)[0].GetProperty("stack"u8);
        Assert.Equal(32, stack.GetArrayLength());
        Assert.True(snapshot.GetProperty("truncated"u8).GetBoolean());
        Assert.DoesNotContain(".cs", stack.GetRawText());
    }

    private sealed class Deep(Exception error) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => At(50);

        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
        private void At(int depth)
        {
            if (depth == 0) throw error;
            At(depth - 1);
            GC.KeepAlive(this);
        }
    }

    [Fact]
    public void AggregateIsBoundedAndNeverFlattensAllMessagesIntoTheParent()
    {
        // WorkflowInvoker unwraps a top-level AggregateException to its first cause.
        var error = new InvalidOperationException("Failed group",
            new AggregateException(Enumerable.Range(1, 24).Select(n => new ArgumentException("child-" + n))));
        var snapshot = Run(new Fail(error), error);
        var causes = snapshot.GetProperty("exceptions"u8);
        Assert.Equal(8, causes.GetArrayLength());
        Assert.Null(causes[1].GetProperty("message"u8).GetString());
        Assert.Equal(1, causes[7].GetProperty("parent"u8).GetInt32());
        Assert.DoesNotContain("child-7", snapshot.GetRawText());
        Assert.True(snapshot.GetProperty("truncated"u8).GetBoolean());
    }

    private JsonElement Run(Activity root, Exception error, RunConfiguration? settings = null, IExecutorRuntime? runtime = null)
    {
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [new FlightRecorderExtension()],
            captureArguments: true, projectSettings: settings);
        if (runtime != null) invoker.Extensions.Add(runtime);
        Assert.Same(error, Record.Exception(() => invoker.Invoke(TimeSpan.FromSeconds(15))));
        return JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Assert.Single(_root.GetFiles()).FullName));
    }

    public class Job : DispatchProxy
    {
        public Guid Id { get; } = Guid.NewGuid();
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_JobId" => Id,
            "get_WorkflowFilePath" => @"C:\SecretFolder\Main.xaml",
            _ => null
        };
    }

    private sealed class Fail(Exception error) : CodeActivity
    {
        public bool Private { get; init; }
        public InArgument<string> Input { get; set; } = new();
        public InArgument<string> Password { get; set; } = new();
        protected override void Execute(CodeActivityContext context) => throw error;
    }
}
