using System.Activities;
using System.Activities.Statements;
using System.Activities.Tracking;
using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Diagnostics.Activities.Tests;

public sealed class FlightTargetTests : IDisposable
{
    private const string Alias = "SUPER_FLIGHT_RECORDER";
    private const string Prefix = RecorderSettings.Prefix;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private readonly Lazy<DirectoryInfo> _root = new(FlightFilesTests.TemporaryFolder);
    private string Destination => Path.Combine(_root.Value.FullName, "private-recorder-path");

    // The test host must never inherit an operator's file target or pruning policy.
    // AssemblyInfo disables parallel execution while a test supplies synthetic values.
    [ModuleInitializer]
    internal static void ClearFlightSettings()
    {
        Environment.SetEnvironmentVariable(Alias, null);
        Environment.SetEnvironmentVariable("SUPER_FAILURE_SNAPSHOT", null);
        foreach (var key in new[] { "Enabled", "Directory", "MaxFiles", "RetentionDays", "VariableNames",
                     "IncludeMessages", "IncludeStack", "IncludeScreenshotReference" })
            Environment.SetEnvironmentVariable(RunConfiguration.Variable("Super.Diagnostics.FailureSnapshot." + key), null);
        foreach (var key in new[] { "Enabled", "CaptureArguments", "Targets", "Directory",
                     "MaxTransitions", "MaxBytes", "MaxFiles", "RetentionDays" })
            Environment.SetEnvironmentVariable(RunConfiguration.Variable(Prefix + key), null);
    }

    public void Dispose()
    {
        ClearFlightSettings();
        if (_root.IsValueCreated) _root.Value.Delete(recursive: true);
    }

    [Fact]
    public void SuccessfulWorkflowAndHandledFailureNeverCreateTheConfiguredDirectory()
    {
        var extension = ToFile();
        Invoke(new Sequence { Activities = { Step("Receive invoice") } }, extension);
        var handled = new TryCatch
        {
            Try = Fail("Check invoice"),
            Catches = { new Catch<InvalidOperationException>
            {
                Action = new ActivityAction<InvalidOperationException> { Handler = Step("Recover") }
            } }
        };
        Invoke(handled, extension);
        Assert.False(Directory.Exists(Destination));
    }

    [Fact]
    public void UnhandledFailurePublishesOneFileEndingWithTheFaultSource()
    {
        var root = new Sequence
        {
            DisplayName = "Outer cleanup",
            Activities = { Step("Receive invoice"), Fail("Check invoice") }
        };
        var error = Assert.Throws<InvalidOperationException>(() => Invoke(root, ToFile()));
        Assert.Equal("Synthetic failure", error.Message);
        var record = SingleRecord();
        Assert.Equal("unhandled", record.GetProperty("reason"u8).GetString());
        var steps = record.GetProperty("transitions"u8);
        var last = steps[steps.GetArrayLength() - 1];
        Assert.Equal(ActivityStates.Faulted, last.GetProperty("state"u8).GetString());
        Assert.Equal("Check invoice", last.GetProperty("displayName"u8).GetString());
    }

    [Fact]
    public void EnvironmentActivationHonorsLimitsAndManualFlushPreservesTheHistory()
    {
        Environment.SetEnvironmentVariable(Alias, "true");
        Environment.SetEnvironmentVariable("SUPER_DIAGNOSTICS_FLIGHT_RECORDER_TARGETS", "File");
        Environment.SetEnvironmentVariable("SUPER_DIAGNOSTICS_FLIGHT_RECORDER_DIRECTORY", Destination);
        Environment.SetEnvironmentVariable("SUPER_DIAGNOSTICS_FLIGHT_RECORDER_MAX_TRANSITIONS", "3");
        Environment.SetEnvironmentVariable("SUPER_DIAGNOSTICS_FLIGHT_RECORDER_MAX_BYTES", "4096");
        var result = FlushAndRead(new FlightRecorderExtension());
        Assert.True(result.Enabled);
        Assert.True(result.Written);
        Assert.Equal(3, result.Count);
        Assert.True(result.Dropped > 0);
        Assert.InRange(Encoding.UTF8.GetByteCount(result.Json), 1, 4096);
        var saved = SingleRecord();
        var current = JsonSerializer.Deserialize<JsonElement>(result.Json);
        Assert.Equal("manual", saved.GetProperty("reason"u8).GetString());
        Assert.Equal("read", current.GetProperty("reason"u8).GetString());
        Assert.Equal(result.Count, current.GetProperty("count"u8).GetInt32());
        Assert.Equal(result.Dropped, current.GetProperty("dropped"u8).GetInt64());
        Assert.Equal(saved.GetProperty("workflowInstanceId"u8).GetGuid(), current.GetProperty("workflowInstanceId"u8).GetGuid());
        var history = current.GetProperty("transitions"u8);
        Assert.Equal(result.Count, history.GetArrayLength());
        Assert.Equal(saved.GetProperty("transitions"u8).GetRawText(), history.GetRawText());
        Assert.Contains(history.EnumerateArray(), t => t.GetProperty("displayName"u8).GetString() == "Check invoice");
    }

    [Fact]
    public void DisabledRecorderReturnsEmptyOutputsEvenWhenTheShortSwitchIsTrue()
    {
        Environment.SetEnvironmentVariable(Alias, "true");
        Environment.SetEnvironmentVariable("SUPER_DIAGNOSTICS_FLIGHT_RECORDER_ENABLED", "false");
        var result = FlushAndRead(new FlightRecorderExtension());
        Assert.Equal(new Reading(false, false, "", 0, 0), result);
    }

    [Fact]
    public void RepeatedManualFailuresUseTheCurrentRobotsWarningBudget()
    {
        File.WriteAllText(Destination, "preexisting");
        var root = new Sequence
        {
            Activities = { new SuperInitialize { AdditionalEvents = WorkflowEvents.Faults | WorkflowEvents.Lifecycle } }
        };
        for (int i = 0; i < 10; i++) root.Activities.Add(new FlushFlightRecorder());
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var job = new WorkflowInvoker(root).UseSuperExtensions(root, [ToFile()]);
        job.Extensions.Add(runtime);
        job.Invoke(Limit);
        var messages = ((RecordingExecutorRuntime)runtime).Messages;
        Assert.Equal(3, messages.Count(message => message.Contains("SUPER-D014")));
        Assert.Contains(messages, message => message.Contains("flight recorder target"));
        Assert.DoesNotContain(messages, message => message.Contains("private-recorder-path"));
    }

    [Fact]
    public void UnwritableTargetReportsFailureWithoutExposingThePathOrChangingTheOutcome()
    {
        File.WriteAllText(Destination, "preexisting");
        using var listener = new Warnings();
        var result = FlushAndRead(ToFile());
        Assert.False(result.Written);
        Assert.True(result.Enabled);
        Assert.True(result.Count > 0);
        Assert.Contains("Check invoice", result.Json);
        var original = Assert.Throws<InvalidOperationException>(() => Invoke(Fail("Check invoice"), ToFile()));
        Assert.Equal("Synthetic failure", original.Message);
        Assert.Null(original.InnerException);
        Assert.Contains(listener.Messages, text => text.Contains("SUPER-D014"));
        Assert.DoesNotContain("private-recorder-path", original + result.Json + string.Join(" ", listener.Messages));
        Assert.Equal("preexisting", File.ReadAllText(Destination));
    }

    [Fact]
    public void SettingsAreOptInAndFileAccessRequiresAnOperatorControlledLocation()
    {
        Assert.Same(RecorderSettings.Off, RecorderSettings.Read(null));
        var values = new Dictionary<string, string> { [Prefix + "Enabled"] = "true" };
        var defaults = RecorderSettings.Read(new RunConfiguration(inputs: values));
        Assert.True(defaults.Enabled);
        Assert.False(defaults.Arguments);
        Assert.Equal((FlightTarget.RobotLog, 100, 256 * 1024, 10, 7),
            (defaults.Targets, defaults.Count, defaults.Bytes, defaults.Files, defaults.Days));
        values[Prefix + "Targets"] = "File";
        Assert.Same(RecorderSettings.Off, RecorderSettings.Read(new RunConfiguration(inputs: values)));
        values[Prefix + "Directory"] = Destination;
        Assert.Same(RecorderSettings.Off, RecorderSettings.Read(new RunConfiguration(inputs: values)));
        values[Prefix + "Directory"] = "relative";
        Assert.Same(RecorderSettings.Off, RecorderSettings.Read(new RunConfiguration(machine: () => values)));
        values[Prefix + "Directory"] = Destination;
        values[Prefix + "Targets"] = " robotlog, FILE, Sinks ";
        values[Prefix + "CaptureArguments"] = "true";
        var settings = RecorderSettings.Read(new RunConfiguration(machine: () => values));
        Assert.True(settings.Enabled);
        Assert.True(settings.Arguments);
        Assert.Equal(Destination, settings.Directory);
        Assert.Equal(FlightTarget.RobotLog | FlightTarget.File | FlightTarget.Sinks, settings.Targets);
        Assert.False(Directory.Exists(Destination));
        var disabled = new RunConfiguration(machine: () => values, environment: k => k == "SUPER_DISABLED" ? "true" : null);
        Assert.Same(RecorderSettings.Off, RecorderSettings.Read(disabled));
    }

    [Theory]
    [InlineData(1, 4096, 1, 1)]
    [InlineData(100000, 8388608, 10000, 3650)]
    public void AcceptsTheExactLimitBoundaries(int count, int bytes, int files, int days)
    {
        var settings = RecorderSettings.Read(new RunConfiguration(inputs: new()
        {
            [Prefix + "Enabled"] = "true",
            [Prefix + "MaxTransitions"] = count.ToString(),
            [Prefix + "MaxBytes"] = bytes.ToString(),
            [Prefix + "MaxFiles"] = files.ToString(),
            [Prefix + "RetentionDays"] = days.ToString()
        }));
        Assert.True(settings.Enabled);
        Assert.Equal((count, bytes, files, days), (settings.Count, settings.Bytes, settings.Files, settings.Days));
    }

    [Theory]
    [InlineData("Enabled", "yes")]
    [InlineData("CaptureArguments", "sometimes")]
    [InlineData("Targets", "RobotLog,invalid")]
    [InlineData("Targets", "")]
    [InlineData("MaxTransitions", "0")]
    [InlineData("MaxTransitions", "100001")]
    [InlineData("MaxBytes", "4095")]
    [InlineData("MaxBytes", "8388609")]
    [InlineData("MaxFiles", "0")]
    [InlineData("MaxFiles", "10001")]
    [InlineData("RetentionDays", "0")]
    [InlineData("RetentionDays", "3651")]
    public void InvalidSettingsDisableRecording(string field, string input)
    {
        var settings = new Dictionary<string, string> { [Prefix + "Enabled"] = "true", [Prefix + field] = input };
        Assert.Same(RecorderSettings.Off, RecorderSettings.Read(new RunConfiguration(inputs: settings)));
    }

    [Theory]
    [InlineData("Enabled", "false")]
    [InlineData("Enabled", "invalid")]
    [InlineData("Targets", "Sinks")]
    [InlineData("Targets", "invalid")]
    [InlineData("Directory", "relative")]
    [InlineData("MaxTransitions", "1")]
    [InlineData("MaxFiles", "1")]
    [InlineData("RetentionDays", "1")]
    [InlineData("CaptureArguments", "true")]
    [InlineData("MaxBytes", "asset:Missing")]
    public void AProjectCannotTurnOffOrChangeTheRecorderOfTheOperator(string field, string value)
    {
        var operators = new Dictionary<string, string>
        {
            [Prefix + "Enabled"] = "true", [Prefix + "Targets"] = "File", [Prefix + "Directory"] = Destination
        };
        foreach (bool machine in new[] { true, false })
        {
            var run = new RunConfiguration(inputs: new() { [Prefix + field] = value },
                machine: () => machine ? operators : new Dictionary<string, string>(),
                environment: name => !machine && operators.FirstOrDefault(pair =>
                    name == (pair.Key == Prefix + "Enabled" ? Alias : RunConfiguration.Variable(pair.Key))) is { Key: not null } found ? found.Value : null);

            var settings = RecorderSettings.Read(run);

            Assert.True(settings.Enabled);
            Assert.False(settings.Arguments);
            Assert.False(run.Failed);
            Assert.Equal((FlightTarget.File, Destination, 100, 256 * 1024, 10, 7),
                (settings.Targets, settings.Directory, settings.Count, settings.Bytes, settings.Files, settings.Days));
        }
    }

    private FlightRecorderExtension ToFile() => new(new RecorderSettings
    {
        Enabled = true, Targets = FlightTarget.File, Directory = Destination
    });

    private JsonElement SingleRecord()
    {
        string path = Assert.Single(Directory.GetFiles(Destination));
        Assert.EndsWith(".jsonl", path);
        return JsonSerializer.Deserialize<JsonElement>(Assert.Single(File.ReadAllLines(path)));
    }

    private static Sequence Step(string name) => new() { DisplayName = name };

    private static Throw Fail(string name) => new()
    {
        DisplayName = name,
        Exception = new InArgument<Exception>(_ => new InvalidOperationException("Synthetic failure"))
    };

    private static void Invoke(Activity root, FlightRecorderExtension extension) =>
        new WorkflowInvoker(root).UseSuperExtensions(root, [extension]).Invoke(Limit);

    private sealed record Reading(bool Written, bool Enabled, string Json, int Count, long Dropped);

    private static Reading FlushAndRead(FlightRecorderExtension extension)
    {
        var written = new Variable<bool>();
        var enabled = new Variable<bool>();
        var json = new Variable<string>();
        var count = new Variable<int>();
        var dropped = new Variable<long>();
        var results = new List<Reading>();
        var root = new Sequence
        {
            Variables = { written, enabled, json, count, dropped },
            Activities =
            {
                Step("Receive invoice"), Step("Check invoice"),
                new FlushFlightRecorder { Written = written },
                new GetFlightRecorder { Enabled = enabled, Json = json, Count = count, Dropped = dropped },
                new AddToCollection<Reading>
                {
                    Collection = new InArgument<ICollection<Reading>>(_ => results),
                    Item = new InArgument<Reading>(c =>
                        new Reading(written.Get(c), enabled.Get(c), json.Get(c), count.Get(c), dropped.Get(c)))
                }
            }
        };
        Invoke(root, extension);
        return Assert.Single(results);
    }

    private sealed class Warnings : EventListener
    {
        internal ConcurrentQueue<string> Messages { get; } = new();
        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "M.Super.Extensions") EnableEvents(source, EventLevel.Warning);
        }

        protected override void OnEventWritten(EventWrittenEventArgs item)
        {
            if (item.EventSource.Name == "M.Super.Extensions" && item.Payload != null)
                Messages.Enqueue(string.Join(" ", item.Payload));
        }
    }
}
