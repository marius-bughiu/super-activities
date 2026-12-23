using System.Activities;
using System.Activities.Statements;
using System.Diagnostics.Tracing;
using Super.Extensions;
using UiPath.Core.Activities;
using Xunit;
using static Super.Extensions.TelemetryConventions;
using static Super.Siem.Activities.Tests.SecurityActivityTests;
using static Super.Siem.Activities.Tests.SecurityTestData;

namespace Super.Siem.Activities.Tests;

/// <summary>
/// What every destination beside the file must do. The event log is not registered on the machine of these tests,
/// so they observe what a job does without it. EventLogTests covers a registered log.
/// </summary>
public sealed class DestinationTests : IDisposable
{
    private readonly RobotJob _job = new();
    private readonly TraceSession _trace = new();
    private readonly List<bool> _results = [];

    public void Dispose()
    {
        _trace.Dispose();
        _job.Dispose();
    }

    private int Logged(string code) => _job.Messages.Count(message => message.Contains(code));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithoutRegistrationTheFileAndEtwKeepTheRecords(bool all)
    {
        RobotJob.Set("EVENT_LOG_ENABLED", "true");
        if (all) RobotJob.Set("EVENT_LOG_ALL_EVENTS", "true");
        Assert.Null(_job.Run(SampleProcessTests.Sample()));

        var records = _job.Records;
        Assert.Equal(SampleProcessTests.Everything, records.Select(record => record.Kind()));
        Assert.Equal(records.Where(record => all || record.Kind().StartsWith("run.")).Select(record => record.GetRawText()),
            _trace.Records.Select(record => record.GetRawText()));
        Assert.All(SampleProcessTests.Private, text => Assert.DoesNotContain(_trace.Events, item =>
            item.Payload!.Any(value => ((string)value!).Contains(text))));
        // One line tells the operator what is missing and what to do. Nothing was lost, so nothing else is logged.
        var line = Assert.Single(_job.Messages, message => message.Contains("SUPER-D014"));
        // The script registers a log on Windows. It cannot help on another system.
        Assert.Equal(OperatingSystem.IsWindows(), line.Contains("Register-SuperEventLog.ps1"));
        Assert.Equal(!OperatingSystem.IsWindows(), line.Contains("Super.Siem.StandardOutput.Enabled"));
        Assert.Equal(0, Logged("SUPER-D008") + Logged("SUPER-D009"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMissingEventLogConfirmsNothingAndKeepsTheJobRunning(bool file)
    {
        if (!file) RobotJob.Set("FILE_DIRECTORY", null);
        RobotJob.Set("EVENT_LOG_ENABLED", "true");
        RobotJob.Set("EVENT_LOG_ALL_EVENTS", "true");
        Assert.Null(_job.Run(Job(Send("AccessApproved", _results), Test(_results))));

        // ETW received both events, but nobody confirms that somebody listened.
        Assert.Equal(["run.started", "business", "test", "run.completed"], _trace.Records.Select(record => record.Kind()));
        Assert.Equal([file, false], _results);
        Assert.Equal(file ? 4 : 0, _job.Records.Length);
        Assert.Equal((1, 1, 0), (Logged("SUPER-D014"), Logged("SUPER-D009"), Logged("SUPER-D008")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADestinationCanTakeOnlyRunsAndTests(bool another)
    {
        var (runs, everything) = (new Memory(), new Memory());
        var destinations = new List<SecurityDestination> { new(runs.Open, AllEvents: false) };
        if (another) destinations.Add(new(everything.Open));
        Assert.Null(_job.Run(Job(Send("AccessApproved", _results), Test(_results), new GetRobotCredential()),
            new SecurityEventForwarder(new SecuritySettings { Enabled = true, Destinations = destinations })));

        Assert.Equal([another, true], _results);
        Assert.Equal(["run.started", "test", "run.completed"], runs.Records.Select(record => record.Kind()));
        Assert.Equal(another ? ["run.started", "business", "test", "credential.read", "run.completed"] : [],
            everything.Records.Select(record => record.Kind()));
        // The operator chose this, so it is no warning.
        Assert.Equal(0, Logged("SUPER-D008"));
        Assert.Empty(_trace.Events);
    }

    [Fact]
    public void ADestinationThatWantsAnEventAndRefusesItIsReported()
    {
        SinkPipeline Closed()
        {
            var pipeline = new Memory().Open();
            pipeline.Dispose();
            return pipeline;
        }
        Assert.Null(_job.Run(new Sequence { Activities = { new SuperInitialize(), Send("AccessApproved", _results) } },
            new SecurityEventForwarder(new SecuritySettings { Enabled = true, Destinations = [new(Closed), new(new Memory().Open, AllEvents: false)] })));
        Assert.Equal([false], _results);
        Assert.Single(_job.Messages, message => message.Contains("No destination accepted a security event."));
    }

    // A failed lookup of another extension stops the output of the run. ETW must not continue without the other destinations.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AConfigurationThatFailsDuringTheRunStopsEveryDestination(bool fail, bool retry)
    {
        var memory = new Memory();
        _job.ProjectSettings["Probe.Setting"] = fail ? "asset:Missing" : "text";
        // The record of the failed step waits for the name of the exception, and the lookup fails before it comes.
        Activity step = new StartProcess { Error = new TimeoutException() };
        if (retry) step = new TryCatch { Try = step, Catches = { new Catch<TimeoutException> { Action = new() { Handler = new SuperInitialize() } } } };
        var error = _job.Run(Job(step), new SecurityEventForwarder(new SecuritySettings
        {
            Enabled = true, Destinations = [new(memory.Open, Traced: true)]
        }), new Lookup());

        Assert.Equal(retry ? null : typeof(TimeoutException), error?.GetType());
        string[] failed = ["run.started"], complete = ["run.started", "process.start", fail ? "run.completed" : "run.faulted"];
        Assert.Equal(fail && !retry ? failed : complete, memory.Records.Select(record => record.Kind()));
        Assert.Equal(memory.Records.Select(record => record.GetRawText()), _trace.Records.Select(record => record.GetRawText()));
        Assert.Equal(fail ? 1 : 0, Logged("SUPER-D004"));
    }

    // A project can hold a mistake or a rule for its own extensions. It must not cost the operator the record of a run.
    [Theory]
    [InlineData(SiemSettingKeys.ActivityMap, "[]")]
    [InlineData(SiemSettingKeys.ActivityMap, "asset:Missing")]
    [InlineData(SiemSettingKeys.Properties, "not valid")]
    [InlineData(SuperExtensionsSettingKeys.SensitiveNames, "Message,Record,service.name,host.name,user.name")]
    [InlineData(SuperExtensionsSettingKeys.RedactionPolicy, """{"mode":"drop","patterns":["security","Executor"]}""")]
    [InlineData(SuperExtensionsSettingKeys.VolumePolicy, """{"exclude":["*"]}""")]
    [InlineData("Super.Siem.EventLog.Enabled", "false")]
    [InlineData("Super.Siem.EventLog.AllEvents", "not valid")]
    [InlineData("Super.Siem.StandardOutput.Enabled", "not valid")]
    public void AProjectCannotRemoveARunFromTheEventLog(string key, string value)
    {
        RobotJob.Set("EVENT_LOG_ENABLED", "true");
        _job.ProjectSettings[key] = value;
        Assert.Null(_job.Run(SampleProcessTests.Sample()));
        Assert.Equal(["run.started", "run.completed"], _trace.Records.Select(record => record.Kind()));
        Assert.All(_trace.Records, record => Assert.Equal((_job.Id.ToString("D"), "Sample process", Environment.MachineName, Environment.UserName),
            (record.Text(JobKey), record.Text(ServiceName), record.Text(HostName), record.Text(SecurityRecord.UserName))));
    }

    [Theory]
    [InlineData("SUPER_DISABLED", "true")]
    [InlineData("SUPER_DISABLED_EXTENSIONS", "Super.Siem.Activities.SecurityEventForwarder")]
    public void TheOperationsSwitchesSilenceEveryDestination(string variable, string value)
    {
        RobotJob.Set("EVENT_LOG_ENABLED", "true");
        RobotJob.Set("EVENT_LOG_ALL_EVENTS", "true");
        Environment.SetEnvironmentVariable(variable, value);
        try { Assert.Null(_job.Run(Job(Send("AccessApproved", _results), Test(_results), new GetRobotCredential()))); }
        finally { Environment.SetEnvironmentVariable(variable, null); }
        Assert.Equal([false, false], _results);
        Assert.Empty(_trace.Events);
        Assert.False(_job.Output.Exists);
    }

    [Fact]
    public void AFaultyListenerDisturbsNeitherTheJobNorTheOtherDestinations()
    {
        using var faulty = new Faulty();
        RobotJob.Set("EVENT_LOG_ENABLED", "true");
        Assert.Null(_job.Run(SampleProcessTests.Sample()));
        Assert.True(faulty.Calls >= 2);
        // The runtime reports the listener's own failure as event 0.
        Assert.Equal([100, 101], _trace.Events.Select(item => item.EventId).Where(id => id != 0));
        Assert.Equal(SampleProcessTests.Everything, _job.Records.Select(record => record.Kind()));
    }

    [Fact]
    public async Task AListenerThatBlocksDoesNotKeepARecordFromTheFile()
    {
        using var blocking = new Blocking();
        RobotJob.Set("EVENT_LOG_ENABLED", "true");
        var job = Task.Run(() => _job.Run(SampleProcessTests.Sample()));
        Assert.True(blocking.Called.Wait(Limit));
        Assert.True(SpinWait.SpinUntil(() => _job.Output.Exists && _job.Output.GetFiles("*.jsonl").Any(file => Read(file).EndsWith('\n')), Limit));
        Assert.Equal("run.started", Assert.Single(_job.Records).Kind());
        Assert.False(job.IsCompleted);
        blocking.Released.Set();
        Assert.Null(await job.WaitAsync(Limit));
        Assert.Equal(SampleProcessTests.Everything, _job.Records.Select(record => record.Kind()));
    }

    private sealed class Lookup : IActivityExtension
    {
        public string Name => nameof(Lookup);
        public bool AppliesTo(Activity activity) => activity is StartProcess;
        public void OnActivityStarted(ExtensionExecutionContext context) { }
#pragma warning disable SUPEREXP001
        public void OnActivityClosed(ExtensionExecutionContext context) => SuperExtensions.CurrentConfiguration!.Resolve("Probe.Setting");
#pragma warning restore SUPEREXP001
    }

    private sealed class Faulty : EventListener
    {
        internal int Calls;

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "M.Super.Siem") EnableEvents(source, EventLevel.Verbose);
        }

        protected override void OnEventWritten(EventWrittenEventArgs item)
        {
            Calls++;
            throw new InvalidOperationException("private");
        }
    }
    private sealed class Blocking : EventListener
    {
        internal readonly ManualResetEventSlim Called = new(), Released = new();

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "M.Super.Siem") EnableEvents(source, EventLevel.Verbose);
        }

        protected override void OnEventWritten(EventWrittenEventArgs item)
        {
            Called.Set();
            Released.Wait(Limit);
        }
    }
}
