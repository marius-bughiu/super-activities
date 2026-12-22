using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using Super.RobotProbe;
using UiPath.Robot.Activities.Api;
using Xunit;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions.Tests;

public sealed class RobotProbeTests
{
    private const string Prefix = "[SuperExtensions] SuperProbe ";

    [Fact]
    public async Task DiscoveryReportsOnePairPerReferenceStepEvenWithTwoInitializers()
    {
        var host = await Run(Enumerable.Range(1, 20));
        Assert.Single(host.Messages, message => message.Contains("Super attached on") &&
            message.Contains("path=Provider binding=initial"));
        Assert.Single(host.Messages, message => message.Contains("extension inventory: Super.RobotProbe.Observer"));
        Assert.Equal(Enumerable.Range(1, 20).SelectMany(Pair), Observations(host));
        Assert.DoesNotContain(host.Messages, message => message.Contains("synthetic argument"));
    }

    [Fact]
    public async Task ConcurrentJobsKeepTheirOwnLoggerAndTelemetryRules()
    {
        var jobs = await Task.WhenAll(Run([1, 2]), Run([19, 20], """[{"displayName":"Reference step 19","level":"Off"}]"""));
        Assert.Equal(Pair(1).Concat(Pair(2)), Observations(jobs[0]));
        Assert.Equal(Pair(20), Observations(jobs[1]));
    }

    [Fact]
    public void OnlyTheNumberedFixtureWriteLinesAreEligible()
    {
        IActivityExtension probe = new Observer();
        Assert.False(probe.CapturesArguments);
        Assert.False(probe.AppliesTo(new Sequence { DisplayName = "Reference step 1" }));
        foreach (var name in new[] { "Reference step 0", "Reference step 21", "Reference step 01",
                     "Reference step 1 ", "reference step 1", "Reference step 1\nextra" })
            Assert.False(probe.AppliesTo(new WriteLine { DisplayName = name }));
    }

    private static string[] Pair(int step) =>
        [$"{Prefix}step={step} state=Executing", $"{Prefix}step={step} state=Closed"];

    private static IEnumerable<string> Observations(RecordingExecutorRuntime host) =>
        host.Entries.Where(entry => entry.Message.StartsWith(Prefix, StringComparison.Ordinal))
            .Select(entry =>
            {
                Assert.Equal(TraceEventType.Information, entry.Level);
                return entry.Message;
            });

    private static async Task<RecordingExecutorRuntime> Run(IEnumerable<int> steps, string rules = "[]")
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "project.json"),
                """{"dependencies":{"Super.RobotProbe":"[1.0.0]"}}""");
            var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
            var host = (RecordingExecutorRuntime)runtime;
            host.JobInformation = FakeJobInformation.Create(folder.FullName);
            host.Settings = new DictionarySettingsReader(new Dictionary<string, object>
            {
                [SuperExtensionsSettingKeys.ActivityRules] = rules
            });
            var workflow = new Sequence { Activities = { new SuperInitialize(), new SuperInitialize() } };
            foreach (var step in steps)
                workflow.Activities.Add(new WriteLine { DisplayName = $"Reference step {step}", Text = "synthetic argument" });
            var invoker = new WorkflowInvoker(workflow);
            invoker.Extensions.Add(runtime);
            invoker.Extensions.Add(TextWriter.Null);
            await Task.Factory.FromAsync(invoker.BeginInvoke, invoker.EndInvoke, TimeSpan.FromSeconds(10), null);
            return host;
        }
        finally { folder.Delete(recursive: true); }
    }
}
