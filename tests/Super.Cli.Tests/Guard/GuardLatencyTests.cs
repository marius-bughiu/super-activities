using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace Super.Cli.Tests.Guard;

// Other tests would take processor time from the measured processes.
[CollectionDefinition(nameof(GuardLatencyTests), DisableParallelization = true)]
[Collection(nameof(GuardLatencyTests))]
public sealed class GuardLatencyTests(ITestOutputHelper log)
{
    // The limit is wide, because shared CI runners are slow. It still catches work that does not belong into a hook.
    [Fact]
    public async Task TheAnswerArrivesWithinHalfASecond()
    {
        using var guard = new GuardFolder();
        string payload = GuardFolder.Payload("claude-code", "cd Orders && uip or jobs start 5b1c5d3e-94a1-4d0c-9d0f-3c1c2f0a7a11 --folder-path Shared --reason text");
        string policy = GuardFolder.File("policy.json");
        var times = new List<double>();
        for (int i = 0; i < 41; i++)
        {
            long start = Stopwatch.GetTimestamp();
            var (exit, output, error) = await GuardProcess.Run(payload, "--agent", "claude-code", "--audit", guard.Audit, "--policy", policy);
            // The first start fills the file cache.
            if (i > 0) times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            Assert.Equal((0, "deny", ""), (exit, GuardFolder.Decision(output), error));
        }
        times.Sort();
        double p95 = times[(int)Math.Ceiling(times.Count * 0.95) - 1];
        log.WriteLine($"p50 {times[times.Count / 2]:F0} ms, p95 {p95:F0} ms");
        Assert.True(p95 < 500, $"The 95th percentile is {p95:F0} ms.");
    }
}
