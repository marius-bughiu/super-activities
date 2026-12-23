using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Super.Extensions;
using UiPath.Core.Activities;
using Xunit;
using static Super.Siem.Activities.Tests.SecurityActivityTests;
using static Super.Siem.Activities.Tests.SecurityTestData;
using Activity = System.Activities.Activity;

namespace Super.Siem.Activities.Tests;

/// <summary>A test with the real Windows event log. It registers a log on the whole machine, so somebody must ask for it.</summary>
internal sealed class EventLogFactAttribute : FactAttribute
{
    internal static readonly bool Enabled =
        OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("SUPER_TEST_EVENT_LOG") == "1";

    public EventLogFactAttribute() =>
        Skip = Enabled ? null : "Registers a Windows event log. Needs Windows, an elevated prompt and SUPER_TEST_EVENT_LOG=1, as in the Windows jobs of CI.";
}

/// <summary>The event log as an administrator registers it with the script of the package.</summary>
public sealed class RegisteredEventLog : IDisposable
{
    public RegisteredEventLog()
    {
        if (!EventLogFactAttribute.Enabled) return;
        // Never replace the log of a real robot.
        Assert.Null(SecurityEventLogSink.Create());
        Script();
    }

    public void Dispose()
    {
        if (EventLogFactAttribute.Enabled) Uninstall();
    }

    internal static string Uninstall() => Script("-Uninstall", "-Force");

    internal static string Script(params string[] arguments) => PowerShell("powershell.exe", arguments);

    internal static string PowerShell(string edition, string[] arguments) => Run(edition, ["-NoProfile", "-NonInteractive",
        "-ExecutionPolicy", "Bypass", "-File", Path.Combine(Root, "Register-SuperEventLog.ps1"), .. arguments]);

    internal static string Run(string program, string[] arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        // PowerShell 7 passes its module path to the tests. Windows PowerShell could not load its own modules with it.
        start.Environment.Remove("PSModulePath");
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, output + error.Result);
        return output;
    }
}

[SupportedOSPlatform("windows")]
public sealed class EventLogTests(Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<RegisteredEventLog>
{
    private const string Log = SecurityEventLogSink.Log;
    private readonly List<bool> _results = [];

    private static SinkEvent Item(string record) => new("Synthetic", new Dictionary<string, string> { ["Record"] = record });

    private static void Write(string record) =>
        Assert.True(new SecurityEventLogSink().ExportAsync([Item(record)], default).IsCompletedSuccessfully);

    private static string Synthetic() => EventLogContractTests.Largest("run", texts: 0);

    private static string Id(string record) => (string)JsonNode.Parse(record)![Security + "id"]!;

    private static List<EventRecord> Read(EventLogQuery query)
    {
        using var reader = new EventLogReader(query);
        var events = new List<EventRecord>();
        while (reader.ReadEvent() is { } item) events.Add(item);
        return events;
    }

    private static List<EventRecord> Read(string xpath = "*", string log = Log) => Read(new EventLogQuery(log, PathType.LogName, xpath));

    private static string Text(EventRecord item, int position) => (string)item.Properties[position].Value;

    // The tests of .NET do not expect an accepted event to be readable at once. Wait for the expected number too.
    private static EventRecord[] Find(string id, int expected)
    {
        EventRecord[] events = [];
        SpinWait.SpinUntil(() => (events = [.. Read("*[System[EventID >= 100]]").Where(item => Text(item, 1).Contains(id))]).Length >= expected, Limit);
        return events;
    }

    private static void Configure(Action<EventLogConfiguration> change)
    {
        using var log = new EventLogConfiguration(Log);
        change(log);
        log.SaveChanges();
    }

    private static RobotJob Robot(bool all = true)
    {
        var job = new RobotJob();
        RobotJob.Set("EVENT_LOG_ENABLED", "true");
        if (all) RobotJob.Set("EVENT_LOG_ALL_EVENTS", "true");
        return job;
    }

    [EventLogFact]
    public void AJobWritesTheRecordsOfItsFileAsReadableEvents()
    {
        using var job = Robot();
        Assert.IsType<InvalidOperationException>(job.Run(Failing(_results)));
        Assert.Equal([true, true], _results);

        var records = job.Records;
        var events = Find(job.Id.ToString("D"), records.Length);
        Assert.Equal([100, 110, 200, 201, 140, 102], events.Select(item => item.Id));
        Assert.Equal(records.Select(record => record.GetRawText().Replace("%", "\\u0025")), events.Select(item => Text(item, 1)));
        Assert.All(events.Zip(records), pair =>
        {
            var (item, record) = pair;
            Assert.Equal((SecurityEventLogSink.Source, Log, 2), (item.ProviderName, item.LogName, item.Properties.Count));
            Assert.Equal((byte)(item.Id == 102 ? StandardEventLevel.Error : StandardEventLevel.Informational), item.Level);
            Assert.StartsWith(record.Kind() + ": " + record.Outcome() + "\r\n", Text(item, 0));
            Assert.Contains($"\r\nExecutor PID: {Environment.ProcessId}\r\n", Text(item, 0));
            // This is the text in Event Viewer, in forwarded events and in Azure Monitor.
            Assert.Equal(Text(item, 0).TrimEnd(), item.FormatDescription()?.TrimEnd());
            Assert.DoesNotContain("private", item.ToXml());
        });
        Assert.DoesNotContain(job.Messages, message => message.Contains("SUPER-D008") || message.Contains("SUPER-D009") || message.Contains("SUPER-D014"));
        Assert.Contains(job.Messages, message => message.Contains("SUPER-D016") && message.Contains("SecurityEventLog"));
    }

    // One step of each kind that a job can write. The last one ends the job.
    internal static Activity Failing(List<bool> results) => Job(new GetRobotCredential { DisplayName = "Sign in at 100%1" },
        Send("AccessApproved", results), Test(results), new StartProcess { Error = new InvalidOperationException("private") });

    [EventLogFact]
    public void OnlyRunsAndTestsAreWrittenByDefault()
    {
        using var job = Robot(all: false);
        Assert.NotNull(job.Run(Failing(_results)));
        Assert.Equal([true, true], _results);
        Assert.Equal(6, job.Records.Length);
        Assert.Equal([100, 201, 102], Find(job.Id.ToString("D"), 3).Select(item => item.Id));
    }

    [EventLogFact]
    public void TheLargestRecordFitsIntoOneEvent()
    {
        string record = EventLogContractTests.Largest("activity", texts: 512);
        Write(record);
        var expected = SecurityLogEntry.From(Item(record));
        var item = Assert.Single(Find(Id(record), 1));
        Assert.Equal((expected.Message, expected.Record), (Text(item, 0), Text(item, 1)));
        Assert.Equal(expected.Message.TrimEnd(), item.FormatDescription()?.TrimEnd());
    }

    [EventLogFact]
    public async Task ExecutorsThatWriteAtTheSameTimeLoseAndMixNothing()
    {
        const int executors = 4, events = 100;
        string[][] records = [.. Enumerable.Range(0, executors).Select(_ => Enumerable.Range(0, events).Select(_ => Synthetic()).ToArray())];
        int before = Find("", 0).Length;
        await Task.WhenAll(records.Select(executor => Task.Factory.StartNew(() => Array.ForEach(executor, Write), TaskCreationOptions.LongRunning)));
        var written = Find("", before + executors * events).Select(item => Text(item, 1)).ToHashSet();
        Assert.All(records.SelectMany(executor => executor), record => Assert.Contains(record, written));
    }

    [EventLogFact]
    public void TheScriptChangesSettingsWithoutLosingEvents()
    {
        static void Check(int megabytes, EventLogMode mode)
        {
            using var log = new EventLogConfiguration(Log);
            Assert.Equal(((long)megabytes << 20, mode, true, true), (log.MaximumSizeInBytes, log.LogMode, log.IsClassicLog, log.IsEnabled));
            // SYSTEM and administrators have full access. Interactive, service and batch logons can only write.
            // The last one is Event Log Readers.
            Assert.Equal(new SortedDictionary<string, int>
            {
                ["S-1-5-18"] = 0xf0007, ["S-1-5-32-544"] = 7, ["S-1-5-4"] = 2, ["S-1-5-6"] = 2, ["S-1-5-3"] = 2, ["S-1-5-33"] = 2, ["S-1-5-32-573"] = 1
            }, new SortedDictionary<string, int>(new RawSecurityDescriptor(log.SecurityDescriptor).DiscretionaryAcl!.Cast<CommonAce>()
                .ToDictionary(right => right.SecurityIdentifier.Value, right => right.AccessMask)));
        }

        Check(64, EventLogMode.Circular);
        string record = Synthetic();
        Write(record);
        Assert.Single(Find(Id(record), 1));
        int count = Read().Count;
        try
        {
            Assert.Contains("Maximum size: 128 MB. When full: Archive.", RegisteredEventLog.Script("-MaximumSizeMB", "128", "-WhenFull", "Archive"));
            Check(128, EventLogMode.AutoBackup);
        }
        finally { RegisteredEventLog.Script(); }
        Check(64, EventLogMode.Circular);
        Assert.Equal(count, Read().Count);
        // The entry that created the log.
        Assert.Contains("registered", Read("*[System[EventID=1]]").First().FormatDescription());
    }

    // The account of the test without its administrator rights is an ordinary user of the machine.
    [EventLogFact]
    public void AStandardUserCanWriteButNotRead()
    {
        const uint withoutAdministrators = 4; // LUA_TOKEN
        using var administrator = WindowsIdentity.GetCurrent();
        Assert.True(CreateRestrictedToken(administrator.AccessToken, withoutAdministrators, 0, 0, 0, 0, 0, 0, out var token),
            Marshal.GetLastPInvokeErrorMessage());
        using var rights = token;
        using var user = new WindowsIdentity(token.DangerousGetHandle());
        Assert.False(new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator));
        // Interactive, service and batch logons can write. A Robot runs its jobs in one of them.
        bool allowed = user.Groups!.Any(group => group.Value is "S-1-5-4" or "S-1-5-6" or "S-1-5-3");
        Exception? WriteAsUser(string record) => WindowsIdentity.RunImpersonated(token, () => Record.Exception(() => Write(record)));

        string record = Synthetic();
        var error = WriteAsUser(record);
        Assert.True(allowed == (error == null), $"allowed: {allowed}, error: {error}");
        int written = allowed ? 1 : 0;
        Assert.Equal(written, Find(Id(record), written).Length);

        static int Count()
        {
            using var log = new EventLog(Log);
            return log.Entries.Count;
        }
        Assert.True(Count() > 0);
        Assert.NotNull(WindowsIdentity.RunImpersonated(token, () => Record.Exception(() => Count())));

        // An administrator can close the log for everybody else. The job then learns that nothing was written.
        try
        {
            Configure(log => log.SecurityDescriptor = "O:BAG:SYD:(A;;0xf0007;;;SY)(A;;0x7;;;BA)");
            record = Synthetic();
            const int accessDenied = 5;
            Assert.Equal(accessDenied, Assert.IsType<Win32Exception>(WriteAsUser(record)).NativeErrorCode);
            Assert.Empty(Find(Id(record), 0));
        }
        finally { RegisteredEventLog.Script(); }
        Assert.Equal(allowed, WriteAsUser(Synthetic()) == null);
    }

    // The script never selects this mode, but a policy can. Windows then refuses new events instead of replacing old ones.
    [EventLogFact]
    public void AFullLogIsAFailureAndTheFileKeepsTheRecords()
    {
        try
        {
            // An event needs about 60 KB. In CI, Windows once went on replacing old events after this change.
            // Clear the log and change it again if it is not full after 500 events.
            string large = EventLogContractTests.Largest("activity", texts: 512);
            int written = 0;
            Exception? error = null;
            for (int attempt = 1; error == null; attempt++)
            {
                Assert.InRange(attempt, 1, 3);
                EventLogSession.GlobalSession.ClearLog(Log);
                Configure(log => (log.LogMode, log.MaximumSizeInBytes) = (EventLogMode.Retain, 1 << 20));
                for (written = 0; written < 500 && (error = Record.Exception(() => Write(large))) == null; written++) { }
                using var settings = new EventLogConfiguration(Log);
                output.WriteLine($"Attempt {attempt}: {written} events, {settings.LogMode}, {settings.MaximumSizeInBytes} bytes, {settings.SecurityDescriptor}");
            }
            const int logFileFull = 1502;
            Assert.Equal(logFileFull, Assert.IsType<Win32Exception>(error).NativeErrorCode);
            // Tiny events still fit until the last byte is used.
            while ((error = Record.Exception(() => Write(
                $$"""{"{{SecurityRecord.Name}}":"test","{{SecurityRecord.Outcome}}":"Tiny"}"""))) == null) Assert.InRange(++written, 1, 5_000);
            Assert.Equal(logFileFull, Assert.IsType<Win32Exception>(error).NativeErrorCode);
            Assert.Equal(written, Find("", written).Length);

            using var job = Robot();
            Assert.Null(job.Run(Job(Send("AccessApproved", _results), Test(_results))));
            Assert.Equal([true, false], _results);
            Assert.Equal(4, job.Records.Length);
            Assert.Contains(job.Messages, message => message.Contains("SUPER-D009"));
            Assert.Empty(Find(job.Id.ToString("D"), 0));
        }
        finally
        {
            EventLogSession.GlobalSession.ClearLog(Log);
            RegisteredEventLog.Script();
        }
        Write(Synthetic());
    }

    [EventLogFact]
    public void RemovingTheLogStopsRunningJobsFromWritingAndNewJobsFallBack()
    {
        // The destination of a job that started before the removal.
        var open = SecurityEventLogSink.Create();
        try
        {
            Assert.Contains("Removed", RegisteredEventLog.Uninstall());
            Assert.Contains("not registered", RegisteredEventLog.Uninstall());
            Assert.Null(SecurityEventLogSink.Create());

            using var job = Robot();
            Assert.Null(job.Run(Job(Test(_results)),
                new SecurityEventForwarder(new SecuritySettings { Enabled = true, Destinations = [new(open)] })));
            Assert.Null(job.Run(Job(Test(_results))));
            Assert.Equal([false, false], _results);
            Assert.Equal(["run.started", "test", "run.completed"], job.Records.Select(record => record.Kind()));
            Assert.Single(job.Messages, message => message.Contains("Register-SuperEventLog.ps1"));
            // Windows sends the events of an unknown source to the Application log.
            Assert.Empty(Read($"*[System[Provider[@Name='{SecurityEventLogSink.Source}'] and EventID >= 100]]", "Application"));
        }
        // PowerShell 7 can register the log as well.
        finally { RegisteredEventLog.PowerShell("pwsh.exe", []); }

        using var next = Robot();
        Assert.Null(next.Run(Job(Test(_results))));
        Assert.True(_results[^1]);
        Assert.Equal([100, 201, 101], Find(next.Id.ToString("D"), 3).Select(item => item.Id));
    }

    [EventLogFact]
    public void TheCollectorSamplesSelectTheEventsOfAJob()
    {
        using var job = Robot();
        Assert.Null(job.Run(Job(new GetRobotCredential())));
        // The same job as if its host had aborted a second run.
        var aborted = JsonNode.Parse(Synthetic())!.AsObject();
        aborted[SecurityRecord.Name] = "run.completed";
        aborted[SecurityRecord.Outcome] = "Aborted";
        aborted[TelemetryConventions.JobKey] = job.Id.ToString("D");
        Write(aborted.ToJsonString());
        var events = Find(job.Id.ToString("D"), 4);
        Assert.Equal([100, 110, 101, 103], events.Select(item => item.Id));
        Assert.Equal((byte)StandardEventLevel.Error, events[3].Level);
        int[] Ids(IEnumerable<EventRecord> selected) =>
            [.. selected.Where(item => events.Any(written => written.RecordId == item.RecordId)).Select(item => item.Id)];

        Assert.All(EventLogSampleTests.AzureQueries, query => Assert.Equal([100, 110, 101, 103], Ids(Read(query.XPath, query.Log))));
        Assert.Equal([100, 101, 103], Ids(Read(EventLogSampleTests.RunsOnly.XPath, EventLogSampleTests.RunsOnly.Log)));
        Assert.Equal([100, 110, 101, 103], Ids(Read(new EventLogQuery(null, PathType.LogName, EventLogSampleTests.ForwardingQuery))));
        // The query for Defender finds the record in the XML form of the event.
        Assert.All(events, item => Assert.Equal(Text(item, 1),
            Regex.Match(item.ToXml(), EventLogSampleTests.RecordPattern).Groups[1].Value.Replace("&quot;", "\"")));
    }

    // ETW needs no registration. The provider announces itself by its GUID.
    [EventLogFact]
    public void AnEtwSessionReceivesTheEventsOfAJob()
    {
        using var job = Robot();
        const string session = "SuperSecurityTest";
        string file = Path.Combine(AppContext.BaseDirectory, "security.etl"), provider = SecurityTrace.Log.Guid.ToString("B");
        File.Delete(file);
        RegisteredEventLog.Run("logman.exe", ["create", "trace", session, "-p", provider, "0xffffffffffffffff", "0xff", "-bs", "64", "-o", file, "-ets"]);
        try
        {
            // Windows tells the provider about its session a moment later.
            Assert.True(SpinWait.SpinUntil(SecurityTrace.Log.IsEnabled, Limit));
            Assert.Null(job.Run(Job(new GetRobotCredential())));
            // A session loses an event that is larger than its buffer.
            SecurityTrace.Log.Write(Item(EventLogContractTests.Largest("activity", texts: 512)));
        }
        finally { RegisteredEventLog.Run("logman.exe", ["stop", session, "-ets"]); }

        // Events with other IDs describe the provider.
        var events = Read(new EventLogQuery(file, PathType.FilePath)).Where(item => item.ProviderId == SecurityTrace.Log.Guid && item.Id is >= 100 and <= 201);
        Assert.Equal(new[] { 100, 101, 110, 110 }.Select(id => (id, Environment.ProcessId)), events.Select(item => (item.Id, item.ProcessId ?? 0)).Order());
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateRestrictedToken(SafeAccessTokenHandle existing, uint flags, uint disabledCount, nint disabled,
        uint deletedCount, nint deleted, uint restrictedCount, nint restricted, out SafeAccessTokenHandle created);
}
