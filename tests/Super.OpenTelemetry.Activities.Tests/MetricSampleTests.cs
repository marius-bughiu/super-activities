using System.Activities.XamlIntegration;
using System.Globalization;
using Super.Extensions;
using Xunit;
using Names = Super.Extensions.TelemetryConventions;

namespace Super.OpenTelemetry.Activities.Tests;

public sealed class MetricSampleTests
{
    private static string Sample(string file) => Path.Combine(AppContext.BaseDirectory, "Metrics", file);

    [Fact]
    public void TheSampleSendsTheMetricsInItsReadme()
    {
        using var receiver = new Receiver();
        using var job = new TestJob(receiver.Address, metrics: true);
        var workflow = ActivityXamlServices.Load(Sample("Main.xaml"), new ActivityXamlServicesSettings { CompileExpressions = true });
        job.Run(workflow);
        Assert.Empty(job.Warnings);

        static string Value(object value) => value is bool flag ? flag ? "true" : "false" : Convert.ToString(value, CultureInfo.InvariantCulture)!;
        var points = receiver.Points.Where(static point => !point.IsBaseline).ToArray();
        string Row(string name, string values, string attributes) => $"| `{name}` | {values} | {attributes} |";
        var rows = points.Where(static point => point.Name.StartsWith("invoice.", StringComparison.Ordinal)).Select(point => Row(point.Name,
            point.Kind switch
            {
                "gauge" => $"Gauge | {Value(point.Value)}",
                "sum" => $"Counter | {Value(point.Value)}",
                _ => $"Histogram | {point.Count} {(point.Count == 1 ? "value" : "values")} with the sum {Value(point.Sum!)}",
            },
            point.Attributes.Count == 0 ? "None" : string.Join(", ", point.Attributes.Select(static pair => $"`{pair.Key}` is `{Value(pair.Value)}`"))));
        var readme = File.ReadAllLines(Sample("README.md"));
        Assert.Equal(readme.Where(static line => line.StartsWith("| `invoice.", StringComparison.Ordinal)).Order(StringComparer.Ordinal), rows.Order(StringComparer.Ordinal));

        ulong Duration(string type) => Assert.Single(points, point => point.Name == Names.MetricActivityDuration && type.Equals(point.Attributes[Names.ActivityType])).Count;
        Assert.Equal((4ul, 1ul), (Duration("WriteLine"), Duration("Throw")));
        var fault = Assert.Single(points, static point => point.Name == Names.MetricActivityFaults);
        Assert.Equal(("System.TimeoutException", true, 1d), (fault.Attributes[Names.ErrorType], fault.Attributes[Names.FaultHandled], fault.Value));
        Assert.Equal("Closed", Assert.Single(points, static point => point.Name == Names.MetricJobDuration).Attributes[Names.RunOutcome]);
        // The table names every metric that the workflow sends.
        Assert.All(points.Select(static point => point.Name.Replace(TelemetrySchema.Prefix, "")).Distinct(),
            name => Assert.Contains(readme, line => line.StartsWith($"| `{name}` |", StringComparison.Ordinal)));
    }
}
