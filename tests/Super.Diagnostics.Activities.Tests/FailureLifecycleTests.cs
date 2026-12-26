using System.Activities;
using System.Activities.Statements;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using Xunit;

namespace Super.Diagnostics.Activities.Tests;

public sealed class FailureLifecycleTests : IDisposable
{
    private const string DirectoryKey = "SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_DIRECTORY";
    private readonly DirectoryInfo _folder = FlightFilesTests.TemporaryFolder();

    public FailureLifecycleTests()
    {
        Environment.SetEnvironmentVariable("SUPER_FAILURE_SNAPSHOT", "true");
        Environment.SetEnvironmentVariable(DirectoryKey, _folder.FullName);
    }

    public void Dispose()
    {
        FlightTargetTests.ClearFlightSettings();
        _folder.Delete(recursive: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SaveInCatchThenRethrowPreservesTheOriginalAndWritesOnlyTheManualReport(bool bind)
    {
        var error = new InvalidOperationException("Bad amount");
        var root = Handle(Fail("Check amount", error), caught => new Sequence
        {
            Activities = { bind ? Save(caught) : new SaveFailureSnapshot(), new Rethrow() }
        });

        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => Invoke(root)));

        var report = Assert.Single(Reports());
        Assert.Equal("manual", report.GetProperty("reason"u8).GetString());
        AssertSource(report, "Check amount", error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RebindingClearsDetailsButKeepsTheSaveDecision(bool savedBefore)
    {
        var error = new InvalidOperationException("Bad amount");
        var root = Handle(Fail("Check amount", error), caught => new Sequence
        {
            Activities =
            {
                savedBefore ? Save(caught) : new Sequence(),
                new SuperInitialize { AdditionalEvents = WorkflowEvents.Faults | WorkflowEvents.Lifecycle },
                Save(caught),
                new Rethrow()
            }
        });
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => Invoke(root)));

        var report = Assert.Single(Reports());
        Assert.Equal("manual", report.GetProperty("reason"u8).GetString());
        if (savedBefore) AssertSource(report, "Check amount", error);
        else
        {
            AssertUnavailable(report);
            Assert.DoesNotContain("Bad amount", report.GetRawText());
        }
    }

    [Fact]
    public void HandlingWithoutAnExplicitSaveWritesNothing()
    {
        Invoke(Handle(Fail("Check amount", new InvalidOperationException()), _ => new Sequence()));

        Assert.Empty(_folder.GetFileSystemInfos());
    }

    [Fact]
    public void DecliningCatchLeavesTheOriginalSourceOnTheAutomaticReport()
    {
        var error = new InvalidOperationException("Bad amount");
        var root = new TryCatch
        {
            Try = Fail("Check amount", error),
            Catches =
            {
                new Catch<ArgumentException>
                {
                    Action = new ActivityAction<ArgumentException> { Handler = new SaveFailureSnapshot() }
                }
            }
        };

        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => Invoke(root)));

        var report = Assert.Single(Reports());
        Assert.Equal("unhandled", report.GetProperty("reason"u8).GetString());
        AssertSource(report, "Check amount", error);
    }

    [Fact]
    public void UnrelatedExceptionCannotBorrowTheOnlyPendingSource()
    {
        var root = Handle(Fail("Check amount", new InvalidOperationException("Bad amount")),
            _ => new SaveFailureSnapshot
            {
                Failure = new InArgument<Exception>(c => new InvalidOperationException("Unrelated exception"))
            });

        Invoke(root);

        var report = Assert.Single(Reports());
        AssertUnavailable(report);
        Assert.DoesNotContain("Unrelated exception", report.GetRawText());
    }

    [Fact]
    public void TwoPendingFaultsNeedAnExplicitBindingToIdentifyTheSource()
    {
        // Nest handlers so both faults are outstanding during every Save, independent of scheduler timing.
        var first = new InvalidOperationException("Bad amount");
        var second = new ArgumentException("Bad adjustment");
        var root = Handle(Fail("Check amount", first), outer =>
            Handle(Fail("Adjust amount", second), inner => new Sequence
            {
                Activities = { new SaveFailureSnapshot(), Save(outer), Save(inner) }
            }, "inner"));

        Invoke(root);

        var reports = Reports();
        Assert.Equal(3, reports.Length);
        AssertUnavailable(Assert.Single(reports, r => r.GetProperty("sourceStatus"u8).GetString() == "unavailable"));
        AssertSource(For("Check amount"), "Check amount", first);
        AssertSource(For("Adjust amount"), "Adjust amount", second);

        JsonElement For(string step) => Assert.Single(reports, r =>
            r.GetProperty("activityPath"u8).EnumerateArray().LastOrDefault() is { ValueKind: JsonValueKind.Object } leaf &&
            leaf.GetProperty("displayName"u8).GetString() == step);
    }

    [Fact]
    public void FailureInTheHandlerProducesAnAutomaticReportForTheReplacementFault()
    {
        var replacement = new ArgumentException("Bad adjustment");
        var root = Handle(Fail("Check amount", new InvalidOperationException("Bad amount")),
            _ => Fail("Adjust amount", replacement));

        Assert.Same(replacement, Assert.Throws<ArgumentException>(() => Invoke(root)));

        AssertSource(Assert.Single(Reports()), "Adjust amount", replacement);
    }

    [Fact]
    public void ReusedExceptionWithTwoPendingSourcesIsAmbiguous()
    {
        var error = new InvalidOperationException("Reused");
        var root = Handle(Fail("Outer error", error), _ =>
            Handle(Fail("Inner error", error), Save, "inner"));
        Invoke(root);
        AssertUnavailable(Assert.Single(Reports()));
    }

    [Fact]
    public void SavingTheFirstSourceDoesNotSilenceANewThrowOfTheSameException()
    {
        var error = new InvalidOperationException("Reused");
        var root = Handle(Fail("Outer error", error), caught =>
            new Sequence { Activities = { Save(caught), Fail("New error", error) } });
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => Invoke(root)));
        var reports = Reports();
        Assert.Equal(2, reports.Length);
        AssertSource(Assert.Single(reports, r => r.GetProperty("reason"u8).GetString() == "unhandled"), "New error", error);
    }

    [Fact]
    public void ReusingOneExceptionAcrossIterationsSavesBothInstances()
    {
        var error = new InvalidOperationException("Bad amount");
        var root = new ForEach<int>
        {
            Values = new InArgument<IEnumerable<int>>(_ => new[] { 1, 2 }),
            Body = new ActivityAction<int> { Handler = Handle(Fail("Check amount", error), Save) }
        };

        Invoke(root);

        var reports = Reports();
        Assert.Equal(2, reports.Length);
        Assert.All(reports, report => AssertSource(report, "Check amount", error));
        Assert.Distinct(reports.Select(report => Source(report).GetProperty("instanceId"u8).GetString()));
    }

    [Fact]
    public void MachineSettingsCanEnableSnapshotsWithoutFlightTargets()
    {
        var machine = new Dictionary<string, string>
        {
            [FailureSettings.Prefix + "Enabled"] = "true",
            [FailureSettings.Prefix + "Directory"] = _folder.FullName
        };
        var settings = RecorderSettings.Read(new RunConfiguration(machine: () => machine, environment: _ => null));

        Assert.True(settings.Enabled);
        Assert.Equal(FlightTarget.None, settings.Targets);
        var failures = Assert.IsType<FailureSettings>(settings.Failures);
        Assert.Equal(_folder.FullName, failures.Directory);
        Assert.Equal((10, 7), (failures.Files, failures.Days));
    }

    [Theory]
    [InlineData("Enabled", "true")]
    [InlineData("Enabled", "false")]
    [InlineData("Enabled", "invalid")]
    [InlineData("Directory", "elsewhere")]
    [InlineData("MaxFiles", "50")]
    [InlineData("RetentionDays", "1")]
    [InlineData("IncludeMessages", "true")]
    [InlineData("IncludeStack", "true")]
    [InlineData("IncludeScreenshotReference", "true")]
    [InlineData("VariableNames", "InvoiceNumber")]
    public void WorkflowInputsCannotTurnOffOrChangeOperatorSettings(string field, string value)
    {
        var settings = new RunConfiguration(
            inputs: new() { [FailureSettings.Prefix + field] = value },
            machine: () => new Dictionary<string, string>
            {
                [FailureSettings.Prefix + "Enabled"] = "true",
                [FailureSettings.Prefix + "Directory"] = _folder.FullName
            },
            environment: _ => null);

        var failures = Assert.IsType<FailureSettings>(RecorderSettings.Read(settings).Failures);
        Assert.Equal((_folder.FullName, 10, 7, false), (failures.Directory, failures.Files, failures.Days, failures.Screenshot));
        Assert.Equal((true, true), (failures.Details.Messages, failures.Details.Stack));
        Assert.Empty(failures.Variables);
    }

    [Theory]
    [InlineData("Enabled", "invalid")]
    [InlineData("Targets", "invalid")]
    [InlineData("MaxTransitions", "asset:Missing")]
    public void AMistakeInTheProjectsRecorderSettingsKeepsTheSnapshotsOfTheOperator(string field, string value)
    {
        var environment = new Dictionary<string, string>
        {
            ["SUPER_FAILURE_SNAPSHOT"] = "true",
            [DirectoryKey] = _folder.FullName
        };
        var run = new RunConfiguration(
            inputs: new() { [RecorderSettings.Prefix + "Enabled"] = "true", [RecorderSettings.Prefix + field] = value },
            environment: environment.GetValueOrDefault);

        var settings = RecorderSettings.Read(run);

        Assert.True(settings.Enabled);
        Assert.Equal(FlightTarget.None, settings.Targets);
        Assert.NotNull(settings.Failures);
        Assert.False(run.Failed);
    }

    // The policy names the same setting, but a value that the reader refuses stays refused. The workflow cannot set any of them.
    [Theory]
    [InlineData("RetentionDays", "30", false)]
    [InlineData("IncludeMessages", "true", false)]
    [InlineData("IncludeStack", "asset:Missing", false)]
    [InlineData("RetentionDays", "none", true)]
    [InlineData("IncludeMessages", "perhaps", true)]
    public void APolicyDoesNotRepairASettingThatTurnsSnapshotsOff(string field, string value, bool machine)
    {
        using var policy = new PolicyFixture();
        policy.Publish(new Dictionary<string, object>
        {
            [FailureSettings.Prefix + "RetentionDays"] = 3, [FailureSettings.Prefix + "IncludeMessages"] = false, [FailureSettings.Prefix + "IncludeStack"] = false
        });
        policy.Machine[FailureSettings.Prefix + "Enabled"] = "true";
        policy.Machine[FailureSettings.Prefix + "Directory"] = _folder.FullName;
        FailureSettings? Read(Dictionary<string, string> inputs) =>
            RecorderSettings.Read(new RunConfiguration(inputs: inputs, machine: () => policy.Machine, environment: _ => null)).Failures;
        void Applies(FailureSettings? settings) => Assert.Equal((3, new FaultDetailOptions(false, false)), (settings!.Days, settings.Details));
        Applies(Read([]));
        if (machine) policy.Machine[FailureSettings.Prefix + field] = value;
        else Applies(Read(new() { [FailureSettings.Prefix + field] = value }));
        if (machine) Assert.Null(Read([]));
    }

    [Fact]
    public void APolicyDoesNotRepairASettingThatTurnsTheRecorderOff()
    {
        using var policy = new PolicyFixture();
        policy.Publish(new Dictionary<string, object> { [RecorderSettings.Prefix + "RetentionDays"] = 3, [RecorderSettings.Prefix + "CaptureArguments"] = false });
        RecorderSettings Read(string field, string value) => RecorderSettings.Read(new RunConfiguration(inputs: new()
        {
            [RecorderSettings.Prefix + "Enabled"] = "true", [RecorderSettings.Prefix + field] = value
        }, machine: () => policy.Machine, environment: _ => null));
        Assert.Equal((true, 3, false), Read("RetentionDays", "30") is var valid ? (valid.Enabled, valid.Days, valid.Arguments) : default);
        Assert.False(Read("RetentionDays", "none").Enabled);
        Assert.False(Read("CaptureArguments", "perhaps").Enabled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AbsentOrDisabledOptInBlocksBothSaveAndAutomaticCapture(bool explicitlyDisabled)
    {
        if (explicitlyDisabled)
            Environment.SetEnvironmentVariable("SUPER_DIAGNOSTICS_FAILURE_SNAPSHOT_ENABLED", "false");
        else
            Environment.SetEnvironmentVariable("SUPER_FAILURE_SNAPSHOT", null);

        AssertNotSaved();
        var error = new InvalidOperationException();
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => Invoke(Fail("Check amount", error))));
        Assert.Empty(_folder.GetFileSystemInfos());
    }

    [Fact]
    public void FailedWritesReturnEmptyOutputsAndNeverReplaceTheWorkflowError()
    {
        // A regular file in place of a directory also fails for elevated test runners.
        var path = Path.Combine(_folder.FullName, "existing");
        File.WriteAllText(path, "preserve");
        Environment.SetEnvironmentVariable(DirectoryKey, path);
        var error = new InvalidOperationException("Bad amount");
        var root = Handle(Fail("Check amount", error), caught =>
            new Sequence { Activities = { Save(caught), new Rethrow() } });

        AssertNotSaved();
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => Invoke(root)));

        Assert.Equal(path, Assert.Single(_folder.GetFileSystemInfos()).FullName);
        Assert.Equal("preserve", File.ReadAllText(path));
    }

    private static void AssertNotSaved()
    {
        var outputs = Invoke(new SaveFailureSnapshot());
        Assert.False(Assert.IsType<bool>(outputs[nameof(SaveFailureSnapshot.Saved)]));
        Assert.Equal(string.Empty, outputs[nameof(SaveFailureSnapshot.FilePath)]);
        Assert.Equal(string.Empty, outputs[nameof(SaveFailureSnapshot.Json)]);
    }

    private static TryCatch Handle(Activity source, Func<DelegateInArgument<Exception>, Activity> handler,
        string name = "caught")
    {
        var caught = new DelegateInArgument<Exception>(name);
        return new TryCatch
        {
            Try = source,
            Catches =
            {
                new Catch<Exception>
                {
                    Action = new ActivityAction<Exception> { Argument = caught, Handler = handler(caught) }
                }
            }
        };
    }

    private static SaveFailureSnapshot Save(DelegateInArgument<Exception> caught) =>
        new() { Failure = new InArgument<Exception>(c => caught.Get(c)) };

    private static Throw Fail(string name, Exception error) =>
        new() { DisplayName = name, Exception = new InArgument<Exception>(_ => error) };

    private static IDictionary<string, object> Invoke(Activity root) =>
        new WorkflowInvoker(root).UseSuperExtensions(root, [new FlightRecorderExtension()]).Invoke(TimeSpan.FromSeconds(15));

    private JsonElement[] Reports() => _folder.GetFiles("super-failure-*.json")
        .Select(file => JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(file.FullName))).ToArray();

    private static JsonElement Source(JsonElement report) =>
        report.GetProperty("activityPath"u8).EnumerateArray().Last();

    private static void AssertSource(JsonElement report, string name, Exception error)
    {
        Assert.Equal("available", report.GetProperty("sourceStatus"u8).GetString());
        Assert.Equal(name, Source(report).GetProperty("displayName"u8).GetString());
        var cause = Assert.Single(report.GetProperty("exceptions"u8).EnumerateArray());
        Assert.Equal(error.GetType().FullName, cause.GetProperty("type"u8).GetString());
        Assert.Equal(error.Message, cause.GetProperty("message"u8).GetString());
    }

    private static void AssertUnavailable(JsonElement report)
    {
        Assert.Equal("unavailable", report.GetProperty("sourceStatus"u8).GetString());
        Assert.Empty(report.GetProperty("activityPath"u8).EnumerateArray());
        Assert.Empty(report.GetProperty("exceptions"u8).EnumerateArray());
    }
}
