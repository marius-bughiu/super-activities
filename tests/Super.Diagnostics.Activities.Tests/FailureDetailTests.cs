using System.Activities;
using System.Activities.Presentation.ViewState;
using System.Activities.Statements;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Newtonsoft.Json.Linq;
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
    public void NestedExceptionArgumentsRespectDisabledMessages()
    {
        Environment.SetEnvironmentVariable("SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_INCLUDE_MESSAGES", "false");
        var error = new InvalidOperationException("outer-canary");
        var snapshot = Run(new Fail(error)
        {
            Detail = new InArgument<KeyValuePair<string, Exception>>(ctx =>
                new KeyValuePair<string, Exception>("description", new Exception("nested-canary")))
        }, error);
        Assert.Contains("description", snapshot.GetProperty("arguments"u8).GetProperty("Detail"u8).GetString());
        Assert.DoesNotContain("-canary", snapshot.GetRawText());
    }

    [Fact]
    public void EnvironmentFieldsRespectSensitiveNamesAndDroppedRuntimeValues()
    {
        var error = new InvalidOperationException();
        var settings = new RunConfiguration(inputs: new()
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] = """{"mode":"drop","patterns":["NET [0-9]"]}""",
            [SuperExtensionsSettingKeys.SensitiveNames] = "os,sessionType,robotVersion"
        });
        var environment = Run(new Fail(error), error, settings).GetProperty("environment"u8);
        Assert.Equal(ValueRedaction.RedactedValue, environment.GetProperty("os"u8).GetString());
        Assert.Equal(ValueRedaction.RedactedValue, environment.GetProperty("dotNetVersion"u8).GetString());
        Assert.Null(environment.GetProperty("robotVersion"u8).GetString());
        Assert.Equal("unknown", environment.GetProperty("sessionType"u8).GetString());
    }

    [Fact]
    public void RuntimeDescriptionIsMaskedBeforeExport()
    {
        var error = new InvalidOperationException();
        var settings = new RunConfiguration(inputs: new()
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] = """{"mode":"mask","patterns":["NET [0-9]"]}"""
        });
        var environment = Run(new Fail(error), error, settings).GetProperty("environment"u8);
        Assert.DoesNotContain(".NET ", environment.GetProperty("dotNetVersion"u8).GetString()!);
        Assert.Equal(System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            environment.GetProperty("os"u8).GetString());
    }

    [Fact]
    public void MaskedWorkflowFileCannotBeUsedAsASourceLocation()
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        ((RecordingExecutorRuntime)runtime).JobInformation = DispatchProxy.Create<IRunningJobInformation, Job>();
        var error = new InvalidOperationException();
        var fail = new Fail(error);
        WorkflowViewState.SetIdRef(fail, "Check_7");
        var root = new Sequence
        {
            Activities =
            {
                new SuperInitialize { AdditionalEvents = WorkflowEvents.Faults | WorkflowEvents.Lifecycle },
                fail
            }
        };
        var settings = new RunConfiguration(inputs: new()
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] = """{"mode":"mask","patterns":["Main"]}"""
        });
        var snapshot = Run(root, error, settings, runtime);
        var leaf = snapshot.GetProperty("activityPath"u8).EnumerateArray().Last();
        Assert.Equal("Check_7", leaf.GetProperty("idRef"u8).GetString());
        Assert.Null(leaf.GetProperty("workflowFile"u8).GetString());
        Assert.NotEmpty(leaf.GetProperty("workflowFileUnavailable"u8).GetString()!);
        Assert.All(snapshot.GetProperty("flightRecorder"u8).GetProperty("transitions"u8).EnumerateArray(),
            step => Assert.Null(step.GetProperty("workflowFile"u8).GetString()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ChangedOrClippedIdRefIsUnavailable(bool mask)
    {
        var error = new InvalidOperationException();
        var fail = new Fail(error);
        WorkflowViewState.SetIdRef(fail, mask ? "Masked_7" : new string('A', 600));
        var settings = new RunConfiguration(inputs: new()
        {
            [SuperExtensionsSettingKeys.RedactionPolicy] = """{"mode":"mask","patterns":["Masked"]}"""
        });
        var snapshot = Run(fail, error, settings);
        var leaf = snapshot.GetProperty("activityPath"u8)[0];
        Assert.Null(leaf.GetProperty("idRef"u8).GetString());
        Assert.NotEmpty(leaf.GetProperty("idRefUnavailable"u8).GetString()!);
        if (!mask) Assert.True(snapshot.GetProperty("truncated"u8).GetBoolean());
        Assert.All(snapshot.GetProperty("flightRecorder"u8).GetProperty("transitions"u8).EnumerateArray(),
            step => Assert.Null(step.GetProperty("idRef"u8).GetString()));
    }

    [Theory]
    [InlineData("element")]
    [InlineData("property")]
    [InlineData("node")]
    [InlineData("escaped")]
    [InlineData("escaped-name")]
    [InlineData("token")]
    [InlineData("value")]
    public void ScrubsDecodedCredentialsBeforeClippingJson(string kind)
    {
        const string variable = "SUPER_DIAGNOSTICS_TEST_PROBE";
        string? previous = Environment.GetEnvironmentVariable(variable);
        var credential = "canary-before-cut" + new string('x', 1600);
        Environment.SetEnvironmentVariable(variable, credential);
        try
        {
            string text = JsonSerializer.Serialize(new { reference = credential });
            using var json = JsonDocument.Parse(text);
            object payload = kind switch
            {
                "element" => json.RootElement,
                "property" => json.RootElement.EnumerateObject().Single(),
                "node" => JsonNode.Parse(text)!,
                "escaped" => text.Replace("xxx", @"\u0078xx"),
                "escaped-name" => "{\"" + credential.Replace("xxx", @"\u0078xx") + "\":1}",
                "token" => JObject.Parse(text),
                _ => new JValue(credential)
            };
            var error = new InvalidOperationException("Failed");
            var root = new Sequence
            {
                Activities =
                {
                    new ResolveCredential(),
                    new Fail(error) { Payload = new InArgument<object>(_ => payload) }
                }
            };
            var snapshot = Run(root, error);
            Assert.True(snapshot.GetProperty("arguments"u8).TryGetProperty("Payload"u8, out _));
            Assert.DoesNotContain("canary-before-cut", snapshot.GetRawText());
        }
        finally { Environment.SetEnvironmentVariable(variable, previous); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LearningACredentialInCatchInvalidatesCapturedDetailsAndClippedHistory(bool manual)
    {
        const string variable = "SUPER_DIAGNOSTICS_TEST_PROBE";
        string? previous = Environment.GetEnvironmentVariable(variable);
        var credential = "late-canary" + new string('x', 1600);
        Environment.SetEnvironmentVariable(variable, credential);
        try
        {
            var error = new InvalidOperationException("Failed " + credential);
            var caught = new DelegateInArgument<Exception>("caught");
            string? read = null;
            var handler = new Sequence { Activities = { new ResolveAndRead(json => read = json) } };
            if (manual) handler.Activities.Add(new SaveFailureSnapshot
            {
                Failure = new InArgument<Exception>(c => caught.Get(c))
            });
            handler.Activities.Add(new Rethrow());
            var root = new TryCatch
            {
                Try = new Fail(error) { DisplayName = "Check " + credential, Input = "Invoice " + credential },
                Catches =
                {
                    new Catch<Exception>
                    {
                        Action = new ActivityAction<Exception>
                        {
                            Argument = caught,
                            Handler = handler
                        }
                    }
                }
            };
            var snapshot = Run(root, error);
            Assert.NotNull(read);
            Assert.DoesNotContain("late-canary", read);
            Assert.Equal(manual ? "manual" : "unhandled", snapshot.GetProperty("reason"u8).GetString());
            Assert.DoesNotContain("late-canary", snapshot.GetRawText());
            Assert.True(snapshot.GetProperty("flightRecorder"u8).GetProperty("dropped"u8).GetInt64() > 0);
            Assert.Empty(snapshot.GetProperty("arguments"u8).EnumerateObject());
            Assert.Empty(snapshot.GetProperty("exceptions"u8).EnumerateArray());
            Assert.Equal("unavailable", snapshot.GetProperty("sourceStatus"u8).GetString());
            Assert.True(snapshot.GetProperty("truncated"u8).GetBoolean());
        }
        finally { Environment.SetEnvironmentVariable(variable, previous); }
    }

    // A handler often reads the password of a mail server before it reports the failure.
    [Theory]
    [InlineData(ValueRedaction.DefaultMaxLength, true, "Refused [redacted:secret]")]
    [InlineData(ValueRedaction.DefaultMaxLength, true, null, "drop")]
    // The limit leaves "Refused vault-canary-", which nobody recognizes later.
    [InlineData(21, false)]
    public void ASecretThatAHandlerReadsHidesNoMoreThanItself(int limit, bool whole, string? message = null, string mode = "mask")
    {
        var error = new InvalidOperationException("Refused vault-canary-value", new Exception("Order 12"));
        var root = new TryCatch
        {
            Try = new Sequence { DisplayName = "Use vault-canary-value", Activities = { new Fail(error) { DisplayName = "Check fee", Input = "Invoice 4" } } },
            Catches =
            {
                new Catch<Exception>
                {
                    Action = new ActivityAction<Exception> { Handler = new Sequence { Activities = { new ReadSecret(), new Rethrow() } } }
                }
            }
        };
        var snapshot = Run(root, error, new RunConfiguration(inputs: new()
        {
            [SuperExtensionsSettingKeys.MaxValueLength] = limit.ToString(System.Globalization.CultureInfo.InvariantCulture),
            [SuperExtensionsSettingKeys.RedactionPolicy] = $$"""{"id":"late","mode":"{{mode}}"}"""
        }));
        Assert.DoesNotContain("vault", snapshot.GetRawText());
        Assert.Equal(whole ? "available" : "unavailable", snapshot.GetProperty("sourceStatus"u8).GetString());
        Assert.Equal(!whole, snapshot.GetProperty("truncated"u8).GetBoolean());
        Assert.Equal(whole ? [message, "Order 12"] : [],
            snapshot.GetProperty("exceptions"u8).EnumerateArray().Select(cause => cause.GetProperty("message"u8).GetString()));
        Assert.Equal(whole ? [message == null ? "[redacted]" : "Use [redacted:secret]", "Check fee"] : [],
            snapshot.GetProperty("activityPath"u8).EnumerateArray().Select(step => step.GetProperty("displayName"u8).GetString()).Where(name => name != "TryCatch"));
        Assert.Equal(whole, snapshot.GetProperty("arguments"u8).TryGetProperty("Input"u8, out var input) && input.GetString() == "Invoice 4");
    }

    private sealed class ReadSecret : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) =>
            ((RunConfiguration)SuperExtensions.SettingsForRun(context)).Secrets.Add("vault-canary-value");
    }

    // The policy skips a text that it has filtered before, unless its search finds a new secret there. A password from the
    // settings can be too short for this search.
    [Fact]
    public void AShortPasswordThatAHandlerReadsIsWithheldFromAFilteredText()
    {
        const string variable = "SUPER_DIAGNOSTICS_TEST_PROBE";
        string? previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, "canary");
        try
        {
            var error = new InvalidOperationException("""{"password":"one","reply":"Refused canary"}""");
            var root = new TryCatch
            {
                Try = new Fail(error),
                Catches =
                {
                    new Catch<Exception>
                    {
                        Action = new ActivityAction<Exception> { Handler = new Sequence { Activities = { new ResolveAndRead(_ => { }), new Rethrow() } } }
                    }
                }
            };
            var snapshot = Run(root, error);
            Assert.Equal("available", snapshot.GetProperty("sourceStatus"u8).GetString());
            Assert.DoesNotContain("canary", snapshot.GetRawText());
        }
        finally { Environment.SetEnvironmentVariable(variable, previous); }
    }

    [Fact]
    public void EarlierObserverCanResolveACredentialDuringTheSameRecord()
    {
        const string variable = "SUPER_DIAGNOSTICS_TEST_PROBE";
        string? previous = Environment.GetEnvironmentVariable(variable);
        var credential = "observer-canary" + new string('x', 1600);
        Environment.SetEnvironmentVariable(variable, credential);
        try
        {
            var error = new InvalidOperationException();
            var root = new Fail(error) { DisplayName = "Check " + credential, Input = "Invoice " + credential };
            var observer = new ResolveInObserver();
            var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer, new FlightRecorderExtension()],
                captureArguments: true);
            Assert.Same(error, Record.Exception(() => invoker.Invoke(TimeSpan.FromSeconds(15))));
            Assert.True(observer.SawInput);
            string json = File.ReadAllText(Assert.Single(_root.GetFiles()).FullName);
            Assert.DoesNotContain("observer-canary", json);
        }
        finally { Environment.SetEnvironmentVariable(variable, previous); }
    }

    private sealed class ResolveInObserver : IActivityExtension
    {
        public string Name => "First";
        public bool SawInput { get; private set; }
        public bool AppliesTo(Activity activity) => activity is Fail;
        public void OnActivityStarted(ExtensionExecutionContext context) => Inspect(context);
        public void OnActivityClosed(ExtensionExecutionContext context) => Inspect(context);

        private void Inspect(ExtensionExecutionContext context)
        {
            if (!context.Arguments.TryGetValue("Input", out var value) ||
                value is not string text || !text.Contains("observer-canary")) return;
#pragma warning disable SUPEREXP001
            SawInput = SuperExtensions.CurrentConfiguration!.Resolve("Probe.Secret", secret: true,
                environmentVariable: "SUPER_DIAGNOSTICS_TEST_PROBE") != null;
#pragma warning restore SUPEREXP001
        }
    }

    private sealed class ResolveAndRead(Action<string> read) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context)
        {
#pragma warning disable SUPEREXP001
            _ = SuperExtensions.ConfigurationForRun(context)
                .Resolve("Probe.Secret", secret: true, environmentVariable: "SUPER_DIAGNOSTICS_TEST_PROBE");
#pragma warning restore SUPEREXP001
            read(FlightRecorderExtension.GetSnapshot(context)!.Json);
        }
    }

    [Fact]
    public void ResolvedCredentialsAreWithheldBeforeLengthLimitsSplitThem()
    {
        const string variable = "SUPER_DIAGNOSTICS_TEST_PROBE";
        string? previous = Environment.GetEnvironmentVariable(variable);
        var credential = "canary-before-cut" + new string('x', 8192);
        Environment.SetEnvironmentVariable(variable, credential);
        try
        {
            var error = new InvalidOperationException("Failed " + credential, new Exception("Inner " + credential));
            var fail = new Fail(error) { DisplayName = "Check " + credential, Input = "Invoice " + credential };
            WorkflowViewState.SetIdRef(fail, credential);
            var root = new Sequence
            {
                Activities =
                {
                    new ResolveCredential(),
                    fail
                }
            };
            var snapshot = Run(root, error);
            Assert.Null(snapshot.GetProperty("activityPath"u8).EnumerateArray().Last().GetProperty("idRef"u8).GetString());
            Assert.Equal(2, snapshot.GetProperty("exceptions"u8).GetArrayLength());
            Assert.DoesNotContain("canary-before-cut", snapshot.GetRawText());
        }
        finally { Environment.SetEnvironmentVariable(variable, previous); }
    }

    private sealed class ResolveCredential : CodeActivity
    {
        protected override void Execute(CodeActivityContext context)
        {
#pragma warning disable SUPEREXP001
            Assert.NotNull(SuperExtensions.ConfigurationForRun(context)
                .Resolve("Probe.Secret", secret: true, environmentVariable: "SUPER_DIAGNOSTICS_TEST_PROBE"));
#pragma warning restore SUPEREXP001
        }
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
    public void ExcludedContainerWithholdsValuesFromScheduledDescendants()
    {
        var error = new InvalidOperationException("private-error-canary", new Exception("private-cause-canary"));
        var root = new Sequence
        {
            DisplayName = "Private: Process document",
            Activities =
            {
                new Sequence
                {
                    Activities = { new Fail(error) { DisplayName = "Check fee", Input = "private-input-canary" } }
                }
            }
        };
        var snapshot = Run(root, error);
        Assert.Contains("Check fee", snapshot.GetRawText());
        Assert.DoesNotContain("-canary", snapshot.GetRawText());
        Assert.All(snapshot.GetProperty("exceptions"u8).EnumerateArray(), cause =>
        {
            Assert.Null(cause.GetProperty("message"u8).GetString());
            Assert.Empty(cause.GetProperty("stack"u8).EnumerateArray());
        });
    }

    [Fact]
    public void PublicWrapperCannotRevealAnEarlierPrivateCause()
    {
        var hidden = new InvalidOperationException("private-inner-canary", new Exception("private-child-canary"));
        var visible = new ApplicationException("Public description", new AggregateException(hidden));
        var root = new TryCatch
        {
            Try = new Fail(hidden) { Private = true },
            Catches = { new Catch<Exception> { Action = new ActivityAction<Exception> { Handler = new Fail(visible) } } }
        };
        var snapshot = Run(root, visible);
        Assert.Contains("Public description", snapshot.GetRawText());
        Assert.DoesNotContain("private-", snapshot.GetRawText());
        foreach (var cause in snapshot.GetProperty("exceptions"u8).EnumerateArray().Skip(2))
        {
            Assert.Empty(cause.GetProperty("stack"u8).EnumerateArray());
            Assert.Null(cause.GetProperty("message"u8).GetString());
        }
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
        string json = File.ReadAllText(Assert.Single(_root.GetFiles()).FullName);
        FailureSchemaTests.Validate(json);
        return JsonSerializer.Deserialize<JsonElement>(json);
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
        public InArgument<KeyValuePair<string, Exception>> Detail { get; set; } = new();
        public InArgument<object> Payload { get; set; } = new();
        protected override void Execute(CodeActivityContext context) => throw error;
    }
}
