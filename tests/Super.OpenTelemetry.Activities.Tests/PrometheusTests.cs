using System.Globalization;
using System.Text.Json;
using Xunit;
using static Super.OpenTelemetry.Activities.Tests.TestJob;
using Keys = Super.OpenTelemetry.Activities.OpenTelemetrySettingKeys;

namespace Super.OpenTelemetry.Activities.Tests;

/// <summary>Sends the metrics of jobs to the OTLP receiver of a real Prometheus and asks it for the sums.</summary>
public sealed class PrometheusTests
{
    private const string Port = "SUPER_PROMETHEUS_PORT";

    private static string Server => "http://127.0.0.1:" + Environment.GetEnvironmentVariable(Port);

    private static async Task<double> Query(string query)
    {
        // The times of short runs that follow each other can be some milliseconds ahead of the clock, because no time is used
        // twice. Prometheus leaves out what is later than the time of the query.
        var time = DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeSeconds();
        using var client = new HttpClient { Timeout = Limit };
        using var answer = await client.GetAsync((Environment.GetEnvironmentVariable("PROBE_NOW") == "1" ? $"{Server}/api/v1/query?query=" : $"{Server}/api/v1/query?time={time}&query=") + Uri.EscapeDataString(query));
        using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
        var data = Assert.Single(json.RootElement.GetProperty("data").GetProperty("result").EnumerateArray().ToArray());
        return double.Parse(data.GetProperty("value")[1].GetString()!, CultureInfo.InvariantCulture);
    }

    private static TestJob Job(string service)
    {
        var job = new TestJob(Server + "/api/v1/otlp", metrics: true);
        job.Settings[Keys.Preset] = "Prometheus";
        job.Settings[Keys.ServiceName] = service;
        return job;
    }

    [IntegrationFact(Port)]
    public async Task PrometheusStoresLargeAndRepeatedExports()
    {
        var service = "Large " + Guid.NewGuid();
        var (large, orders) = await MetricTests.SendLargeAndRepeated(Server + "/api/v1/otlp", service);
        Assert.Equal(large, await Query($"sum(increase(large_count{{job=\"{service}\"}}[10m] anchored))"), 6);
        Assert.Equal(orders, await Query($"sum(increase(orders_total{{job=\"{service}\"}}[10m] anchored))"), 6);
    }

    [IntegrationFact(Port)]
    public async Task TheQueryForAGaugeReturnsTheHighestLastValue()
    {
        var service = "Backlog " + Guid.NewGuid();
        await MetricTests.RunGauges(() => Job(service));
        Assert.Equal(50, await Query($"max by (job) (last_over_time(invoice_backlog{{job=\"{service}\"}}[1h]))"));
        Assert.Equal(3, await Query($"min by (job) (last_over_time(invoice_backlog{{job=\"{service}\"}}[1h]))"));
    }

    [IntegrationFact(Port)]
    public async Task PrometheusAddsUpJobsWithoutASeriesPerJob()
    {
        var service = "Orders " + Guid.NewGuid();
        var (jobs, total) = await MetricTests.RunJobs(() => Job(service));

        // The queries of docs/metrics.md.
        Task<double> Increase(string metric, string filter = "") => Query($"sum(increase({metric}{{job=\"{service}\"{filter}}}[10m] anchored))");
        const string prefix = "io_github_marius_bughiu_super_";
        Assert.Equal(total, await Increase("orders_total"), 6);
        Assert.Equal(total, await Increase("order_amount_sum"), 6);
        Assert.Equal(jobs, await Increase("order_amount_count"), 6);
        Assert.Equal(jobs, await Increase(prefix + "job_duration_seconds_count", $",{prefix}run_outcome=\"Closed\""), 6);
        Assert.Equal(jobs, await Increase(prefix + "activity_duration_seconds_count", $",{prefix}activity_type=\"Note\""), 6);
        Assert.Equal(MetricTests.Together, await Query($"count(orders_total{{job=\"{service}\"}})"));
        Assert.Equal(MetricTests.Together, await Query($"count(target_info{{job=\"{service}\"}})"));
    }
}
