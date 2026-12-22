using System.Activities;
using System.Activities.Statements;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Super.Extensions;
using Xunit;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.AppInsights.Activities.Tests;

public sealed class StandaloneTrackEventTests
{
    [Fact]
    public async Task StandaloneEventFiltersGridValuesUsingRobotSettings()
    {
        var item = Assert.Single(await Invoke(new TrackEvent
        {
            EventName = "OrderPlaced",
            EventProperties =
            {
                ["Quantity"] = new InArgument<int>(42),
                ["Password"] = new InArgument<string>("private-password"),
                ["CustomerIban"] = new InArgument<string>("private-iban"),
                ["Details"] = new InArgument<object>(_ => new { Region = "EU", Iban = "private-iban" }),
            },
        }, "iban"));

        Assert.Equal("OrderPlaced", Name(item));
        var dimensions = item.GetProperty("properties");
        Assert.Equal("42", dimensions.GetProperty("Quantity").GetString());
        Assert.False(dimensions.TryGetProperty("Password", out _));
        Assert.False(dimensions.TryGetProperty("CustomerIban", out _));
        using var details = JsonDocument.Parse(dimensions.GetProperty("Details").GetString()!);
        Assert.Equal("EU", details.RootElement.GetProperty("Region").GetString());
        Assert.Equal(ValueRedaction.RedactedValue, details.RootElement.GetProperty("Iban").GetString());
        Assert.DoesNotContain("private-", item.GetRawText());
    }

    [Fact]
    public async Task StandaloneSequenceSendsEachEventOnce()
    {
        var events = await Invoke(new Sequence
        {
            Activities =
            {
                new TrackEvent { EventName = "OrderPlaced" },
                new TrackEvent { EventName = "OrderShipped" },
            }
        });

        Assert.Equal(new[] { "OrderPlaced", "OrderShipped" }, events.Select(Name));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentJobsUseTheirOwnDestinationsAndRedactionRules(bool sharedDestination)
    {
        using var both = new Barrier(2);
        var root = new TrackEvent
        {
            EventName = new InArgument<string>(_ => WaitForBothJobs(both)),
            EventProperties =
            {
                ["Buyer"] = new InArgument<string>("A"),
                ["Seller"] = new InArgument<string>("B"),
            },
        };
        WorkflowInspectionServices.CacheMetadata(root);
        JsonElement first, second;
        if (sharedDestination)
        {
            var events = (await Invoke(root, "Buyer", "Seller")).Select(e => e.GetProperty("properties")).ToArray();
            // Both jobs use the same sender, so arrival order is unspecified.
            Assert.Equal(2, events.Length);
            first = Assert.Single(events, p => p.TryGetProperty("Seller", out _));
            second = Assert.Single(events, p => p.TryGetProperty("Buyer", out _));
        }
        else
        {
            var jobs = await Task.WhenAll(Invoke(root, "Buyer"), Invoke(root, "Seller"));
            first = Assert.Single(jobs[0]).GetProperty("properties");
            second = Assert.Single(jobs[1]).GetProperty("properties");
        }
        Assert.NotEqual(first.GetProperty("WorkflowInstanceId").GetGuid(), second.GetProperty("WorkflowInstanceId").GetGuid());
        Assert.False(first.TryGetProperty("Buyer", out _));
        Assert.Equal("B", first.GetProperty("Seller").GetString());
        Assert.False(second.TryGetProperty("Seller", out _));
        Assert.Equal("A", second.GetProperty("Buyer").GetString());
    }

    private static string WaitForBothJobs(Barrier both)
    {
        Assert.True(both.SignalAndWait(TimeSpan.FromSeconds(10)), "The jobs did not overlap.");
        return "OrderPlaced";
    }

    [Fact]
    public async Task EachWorkflowGetsOneRejectionWarningWhenTheExporterBatchesTheirCalls()
    {
        var root = new Sequence
        {
            Activities = { new TrackEvent { EventName = "First" }, new TrackEvent { EventName = "Second" } }
        };
        WorkflowInspectionServices.CacheMetadata(root);
        var events = await InvokeWithResponse(root, reject: true, ["", "", "", ""]);
        Assert.Equal(8, events.Length);
        var jobs = events.GroupBy(e => e.GetProperty("properties").GetProperty("WorkflowInstanceId").GetGuid()).ToList();
        Assert.Equal(4, jobs.Count);
        Assert.All(jobs, job => Assert.Equal(new[] { "First", "Second" }, job.Select(Name)));
    }

    [Fact]
    public async Task LateInitializationSendsEachEventOnceAndTracksOnlyOtherActivities()
    {
        var events = await Invoke(new Sequence
        {
            DisplayName = "Orders",
            Activities =
            {
                new TrackEvent { EventName = "OrderPlaced" },
                new SuperInitialize { DisplayName = "Initialize" },
                new TrackEvent { EventName = "OrderShipped" },
            }
        });

        // The standalone and discovered senders may flush in either order.
        var placed = Assert.Single(events, item => Name(item) == "OrderPlaced");
        var shipped = Assert.Single(events, item => Name(item) == "OrderShipped");
        var steps = events.Where(item => Name(item) == "Step").Select(item => item.GetProperty("properties")).ToArray();
        Assert.Equal(new[] { "Initialize", "Orders" }, steps.Select(p => p.GetProperty("ActivityName").GetString()));
        var workflow = steps[0].GetProperty("WorkflowInstanceId").GetGuid();
        Assert.Equal(workflow, placed.GetProperty("properties").GetProperty("WorkflowInstanceId").GetGuid());
        Assert.Equal(workflow, shipped.GetProperty("properties").GetProperty("WorkflowInstanceId").GetGuid());
        Assert.False(placed.GetProperty("properties").TryGetProperty("OperationId", out _));
        Assert.True(shipped.GetProperty("properties").TryGetProperty("OperationId", out _));
        Assert.Equal(4, events.Length);
    }

    private static string? Name(JsonElement item) => item.GetProperty("name").GetString();

    private static Task<JsonElement[]> Invoke(Activity root, params string[] perJobSensitiveNames)
        => InvokeWithResponse(root, reject: false, perJobSensitiveNames);

    internal static async Task<JsonElement[]> InvokeWithResponse(Activity root, bool reject, string[] perJobSensitiveNames,
        bool versioned = false, Guid jobId = default, string policy = "", Action<TestRobot>? inspectJob = null)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var key = Guid.NewGuid();
        var connection = $"InstrumentationKey={key};IngestionEndpoint=http://{listener.LocalEndpoint}/";
        using var deadline = new CancellationTokenSource(WorkflowTestHost.Timeout);
        var receiver = LoopbackIngestion.ReceiveBatchesAsync(listener, deadline.Token, reject);
        List<string> payload;
        try
        {
            // A job can block at the barrier or during flush. Keep the receiver's worker free.
            var jobs = perJobSensitiveNames.DefaultIfEmpty("").Select(sensitive => Task.Factory.StartNew(
                () => RunJob(root, connection, sensitive, reject, versioned, jobId, policy), deadline.Token,
                TaskCreationOptions.LongRunning, TaskScheduler.Default));
            foreach (var robot in await Task.WhenAll(jobs).WaitAsync(deadline.Token)) inspectJob?.Invoke(robot);
        }
        finally
        {
            await deadline.CancelAsync();
            payload = await receiver;
        }
        return payload.Select(line =>
        {
            using var envelope = JsonDocument.Parse(line);
            Assert.Equal(key, envelope.RootElement.GetProperty("iKey").GetGuid());
            var data = envelope.RootElement.GetProperty("data");
            Assert.Equal("EventData", data.GetProperty("baseType").GetString());
            return data.GetProperty("baseData").Clone();
        }).ToArray();
    }

    private static TestRobot RunJob(Activity root, string connection, string sensitive, bool reject, bool versioned, Guid jobId,
        string policy)
    {
        var robot = TestRobot.Create(WorkflowTestHost.Folder, new Settings(new Dictionary<string, object>
        {
            [AppInsightsSettingKeys.InstrumentationKey] = connection,
            [AppInsightsSettingKeys.EventName] = "Step",
            [AppInsightsSettingKeys.UseVersionedDimensions] = versioned,
            [SuperExtensionsSettingKeys.SensitiveNames] = sensitive,
            [SuperExtensionsSettingKeys.RedactionPolicy] = policy,
        }), jobId);
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(robot);
        invoker.Invoke(WorkflowTestHost.Timeout);
        var log = ((TestRobot)robot).Log;
        if (reject)
        {
            var warning = Assert.Single(log, line => line.EventType == TraceEventType.Warning);
            Assert.DoesNotContain(log, line => line.EventType == TraceEventType.Error);
            Assert.Contains("HTTP 403", warning.Message);
        }
        else Assert.DoesNotContain(log, m => m.EventType is TraceEventType.Warning or TraceEventType.Error);
        return (TestRobot)robot;
    }
}
