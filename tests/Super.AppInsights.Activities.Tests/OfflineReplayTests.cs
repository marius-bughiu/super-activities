using System.Diagnostics;
using System.Net;
using Xunit;

namespace Super.AppInsights.Activities.Tests;

public sealed class OfflineReplayTests
{
    [Fact]
    public async Task ReopeningTheSinkReplaysAnEventAfterServiceUnavailable()
    {
        var storage = Directory.CreateTempSubdirectory("super-replay-");
        var key = Guid.NewGuid().ToString();
        var connection = $"InstrumentationKey={key};IngestionEndpoint=https://127.0.0.1/";
        try
        {
            using (var offline = new TestIngestion { Status = HttpStatusCode.ServiceUnavailable })
            using (var sender = new AzureMonitorEventSink(connection, null, storage.FullName, offline.Transport))
            {
                sender.TrackEvent("Activity", new Dictionary<string, string> { ["ActivityName"] = "Offline step" });
                Assert.Equal(503, Assert.Throws<IngestionException>(sender.Flush).Status);
                Assert.NotEmpty(offline.Events);
            }

            Assert.NotEmpty(storage.EnumerateFiles("*.blob", SearchOption.AllDirectories));
            using var online = new TestIngestion();
            using var reopened = new AzureMonitorEventSink(connection, null, storage.FullName, online.Transport);

            // The exporter drains stored batches asynchronously on startup, without a new event.
            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < TimeSpan.FromSeconds(10) &&
                   (online.Events.IsEmpty || storage.EnumerateFiles("*", SearchOption.AllDirectories).Any()))
                await Task.Delay(20);

            var item = Assert.Single(online.Events);
            Assert.Equal(key, item.GetProperty("iKey").GetString());
            var data = item.GetProperty("data").GetProperty("baseData");
            Assert.Equal("Activity", data.GetProperty("name").GetString());
            Assert.Equal("Offline step", data.GetProperty("properties").GetProperty("ActivityName").GetString());
            Assert.Empty(storage.EnumerateFiles("*", SearchOption.AllDirectories));
        }
        finally
        {
            storage.Delete(recursive: true);
        }
    }
}
