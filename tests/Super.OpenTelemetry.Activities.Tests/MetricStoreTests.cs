using System.Text;
using Super.Extensions;
using Xunit;

namespace Super.OpenTelemetry.Activities.Tests;

/// <summary>Aggregation, encoding and identity without a workflow.</summary>
public sealed class MetricStoreTests
{
    private const string Overflow = "otel.metric.overflow";
    private static readonly DateTime Start = new(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc);

    private static Instrument Metric(string name, MetricKind kind = MetricKind.Counter, string? unit = null) =>
        Instrument.Custom(new(name, kind, 0, unit, [], []));

    private static KeyValuePair<string, object>[] With(string name, object value) => [new(name, value)];

    private static double Sum(IEnumerable<MetricData> data) => data.Sum(static metric => metric.Points.Sum(static point => point.Totals.Sum));

    private static readonly OtlpClient.Reply Unreachable = new("could not be reached"), Refused = new("returned HTTP 400", Refused: true);

    /// <summary>Send what is new, like the worker of the pipeline. Without a backend every request arrives.</summary>
    private static (ReceivedPoint[] Points, OtlpClient.Reply Problem, int Requests) Send(MetricStore store, DateTime now, bool cumulative = true,
        Func<byte[], OtlpClient.Reply>? backend = null)
    {
        var sent = new List<byte[]>();
        var problem = new MetricExport(cumulative, [new("service.name", "s"), new("service.instance.id", "i")], store.Collect(now)).SendAsync(request =>
        {
            sent.Add(request);
            return Task.FromResult(backend?.Invoke(request) ?? default);
        }).GetAwaiter().GetResult();
        return (sent.SelectMany(ReceivedPoint.Read).ToArray(), problem, sent.Count);
    }

    private static Func<byte[], OtlpClient.Reply> Prometheus(PrometheusModel model) => request => model.Store(request) == null ? default : Refused;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMillionActivitiesNeedTheMemoryOfTheirSeries(bool cumulative)
    {
        const int count = 1_000_000;
        var store = new MetricStore(cumulative, 200, Start);
        var instrument = Metric("duration", MetricKind.Histogram, "s");
        void Add(int from, int to)
        {
            // Every value has a new text, as an attribute with an order number.
            for (int i = from; i < to; i++) Assert.True(store.Add(instrument, i % 90, With("order", "Order " + i), custom: true));
        }
        Add(0, count / 100);
        long before = GC.GetTotalMemory(forceFullCollection: true);
        Add(count / 100, count);
        // The texts alone would need more than 40 MB. Other tests leave some objects behind.
        Assert.InRange(GC.GetTotalMemory(forceFullCollection: true) - before, long.MinValue, 5_000_000);
        var points = Send(store, Start.AddMinutes(1), cumulative).Points;
        // The limit for the values of one attribute applies before the one for series.
        Assert.Equal((cumulative ? 2 : 1) * (MetricStore.MaxValues + 1), points.Length);
        Assert.Equal(count, points.Sum(static point => (int)point.Count));
        Assert.Empty(store.Collect(Start.AddMinutes(2)));
    }

    [Fact]
    public void EachLimitCombinesFurtherSeriesOnce()
    {
        int messages = 0;
        var store = new MetricStore(cumulative: false, 150, Start) { Limited = () => messages++ };
        var pairs = Metric("pairs");
        // Few values of each attribute, but many combinations.
        for (int i = 0; i < 400; i++) store.Add(pairs, 1, [new("a", i % 20), new("b", i / 20)]);
        Assert.Equal(1, messages);
        // Known combinations still count, in any order of their attributes.
        store.Add(pairs, 5, [new("b", 0), new("a", 0)]);
        store.Add(Metric("wide"), 1, [.. Enumerable.Range(0, MetricStore.MaxAttributes + 1).Select(static i => new KeyValuePair<string, object>("k" + i, i))]);
        // Text and a number are different values.
        store.Add(Metric("types"), 1, With("v", 1L));
        store.Add(Metric("types"), 1, With("v", "1"));
        Assert.Equal(1, messages);

        var data = store.Collect(Start.AddMinutes(1)).ToDictionary(static metric => metric.Instrument.Name);
        Assert.Equal((151, 405d), (data["pairs"].Points.Count, data["pairs"].Points.Sum(static point => point.Totals.Sum)));
        Assert.Equal(6, data["pairs"].Points[0].Totals.Sum);
        Assert.Equal(Overflow, Assert.Single(Assert.Single(data["wide"].Points).Attributes).Key);
        Assert.Equal(2, data["types"].Points.Count);
    }

    [Fact]
    public void ARunHasALimitedNumberOfNames()
    {
        var store = new MetricStore(cumulative: true, 200, Start);
        for (int i = 0; i < MetricStore.MaxInstruments; i++) Assert.True(store.Add(Metric("m" + i), 1, []));
        Assert.False(store.Add(Metric("one-more"), 1, []));
        Assert.True(store.Add(Metric("M0"), 1, []));
        Assert.False(store.Add(Metric("m0", MetricKind.Gauge), 1, []));
        Assert.False(store.Add(Metric("m0", unit: "s"), 1, []));
        Assert.Equal(MetricStore.MaxInstruments + 1, Sum(store.Collect(Start.AddMinutes(1))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IntervalsDoNotOverlapEvenIfTheClockGoesBack(bool cumulative)
    {
        var store = new MetricStore(cumulative, 200, Start);
        var last = Start;
        double total = 0;
        foreach (double seconds in new[] { 30, 60, -3600, 61, 61, 90 })
        {
            store.Add(Metric("orders"), 2, []);
            total += 2;
            var points = Send(store, Start.AddSeconds(seconds), cumulative).Points;
            Assert.Equal(cumulative && total == 2 ? 2 : 1, points.Length);
            Assert.All(points, point => Assert.True(point.Time > OtlpRequest.Nanoseconds(last)));
            Assert.Equal(cumulative ? (OtlpRequest.Nanoseconds(Start.AddMilliseconds(1)), total) : (OtlpRequest.Nanoseconds(last), 2d),
                (points[^1].Start, points[^1].Value));
            last = store.Exported;
        }
    }

    [Fact]
    public void ALateSeriesStartsCloseToItsFirstValue()
    {
        var store = new MetricStore(cumulative: true, 200, Start);
        var now = Start.AddHours(9);
        store.Add(Metric("orders"), 2, []);
        // Prometheus refuses a zero that is nine hours old, together with everything else in the request.
        Assert.Equal([(OtlpRequest.Nanoseconds(now.AddMinutes(-10)), 0d), (OtlpRequest.Nanoseconds(now), 2d)],
            Send(store, now).Points.Select(static point => (point.Time, point.Value)));
    }

    [Fact]
    public void TheEncodedHistogramHasOneMoreBucketThanLimitsAndNoSumForNegativeValues()
    {
        ReceivedPoint Encode(bool cumulative, params double[] values)
        {
            var store = new MetricStore(cumulative, 200, Start);
            foreach (double value in values) store.Add(Metric("m", MetricKind.Histogram), value, With("flag", true));
            return Send(store, Start.AddMinutes(1), cumulative).Points[^1];
        }
        // A limit belongs to the bucket below it.
        var point = Encode(false, 0, 5, 5.1, 20_000);
        Assert.Equal((16, 15), (point.Buckets.Length, point.Bounds.Length));
        Assert.Equal((1ul, 1ul, 1ul, 1ul), (point.Buckets[0], point.Buckets[1], point.Buckets[2], point.Buckets[15]));
        Assert.Equal((4ul, 20_010.1, (0d, 20_000d)), (point.Count, point.Sum, point.Range));
        Assert.Equal([new("flag", true)], point.Attributes);
        Assert.Null(Encode(false, -1, 5).Sum);
        Assert.Null(Encode(true, 5).Range);
    }

    [Theory]
    [InlineData(8, 2)]
    [InlineData(20, 4)]
    public void AnExportThatNeedsSeveralRequestsArrivesCompletely(int metrics, int expected)
    {
        const int each = 180;
        var store = new MetricStore(cumulative: true, 200, Start);
        // Within the default limits. The zeros and the values have their own requests, each with one time.
        for (int i = 0; i < metrics * each; i++)
            store.Add(Metric("m" + i % metrics, MetricKind.Histogram), i, [new("a", i / metrics % 90), new("b", "A text that is a bit longer than most names of a supplier " + i / metrics / 90)], custom: true);
        var model = new PrometheusModel();
        // An earlier run of the same identity.
        var before = new MetricStore(cumulative: true, 200, Start.AddMinutes(-2));
        before.Add(Metric("m0", MetricKind.Histogram), 1, [new("a", 1), new("b", "A text that is a bit longer than most names of a supplier 0")]);
        Assert.Null(Send(before, Start.AddMinutes(-1), backend: Prometheus(model)).Problem.Error);

        var (points, problem, requests) = Send(store, Start.AddMinutes(1), backend: Prometheus(model));
        Assert.Null(problem.Error);
        Assert.Equal(expected, requests);
        Assert.Equal(2 * metrics * each, points.Length);
        Assert.All(points, static point => Assert.Equal("s", point.Resource["service.name"]));
        // The one is from the earlier run, which began with its own zero.
        Assert.Equal(metrics * each + 1, Enumerable.Range(0, metrics).Sum(i => model.Increase($"m{i}_count")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LongAttributesKeepEachRequestBelowTheLimit(bool cumulative)
    {
        const int count = 200;
        var store = new MetricStore(cumulative, 200, Start);
        // One metric within its default limits. The texts of all its series have more than 2.5 MB.
        for (int i = 0; i < count; i++)
            store.Add(Metric("large", MetricKind.Histogram), 1, [new("row", i % 90), new("block", i / 90),
                .. Enumerable.Range(0, 14).Select(static k => new KeyValuePair<string, object>("k" + k, new string('x', 900)))], custom: true);
        var model = new PrometheusModel();
        var sizes = new List<int>();
        var (points, problem, _) = Send(store, Start.AddMinutes(1), cumulative, request =>
        {
            sizes.Add(request.Length);
            return cumulative ? Prometheus(model)(request) : default;
        });
        Assert.Null(problem.Error);
        Assert.All(sizes, static size => Assert.InRange(size, 1, OtlpRequest.MaxBytes));
        // The parts of a metric fill the requests.
        Assert.Equal(cumulative ? 6 : 3, sizes.Count);
        Assert.Equal(cumulative ? 2 * count : count, points.Length);
        if (cumulative) Assert.Equal(count, model.Increase("large_count"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACumulativeValueArrivesAfterAFailure(bool stored)
    {
        var model = new PrometheusModel();
        // The last job with this identity ended at 5.
        var before = new MetricStore(cumulative: true, 200, Start.AddMinutes(-2));
        before.Add(Metric("both"), 5, []);
        Send(before, Start.AddMinutes(-1), backend: Prometheus(model));

        var store = new MetricStore(cumulative: true, 200, Start);
        store.Add(Metric("only.before"), 7, []);
        store.Add(Metric("both"), 7, []);
        store.Add(Metric("length", MetricKind.Gauge), 3, []);
        // The answer can also get lost after the backend stored the request.
        var failed = Send(store, Start.AddMinutes(1), backend: request =>
        {
            if (stored) Assert.Null(model.Store(request));
            return Unreachable;
        });
        Assert.Equal((Unreachable, 1), (failed.Problem, failed.Requests));
        store.Add(Metric("both"), 1, []);
        store.Add(Metric("late"), 2, []);
        var next = Send(store, Start.AddMinutes(2), backend: Prometheus(model));
        Assert.Null(next.Problem.Error);
        Assert.Equal((7d, 13d, 2d), (model.Increase("only.before"), model.Increase("both"), model.Increase("late")));
        Assert.Equal([3d], model.Last("length"));
        // Everything has arrived now.
        Assert.Empty(store.Collect(Start.AddMinutes(3)));
    }

    [Fact]
    public void WithoutAZeroNoValueLeaves()
    {
        var store = new MetricStore(cumulative: true, 200, Start);
        store.Add(Metric("orders"), 7, []);
        Send(store, Start.AddMinutes(1), backend: static _ => Unreachable);
        // An outage longer than Prometheus accepts old samples.
        var down = Send(store, Start.AddHours(3), backend: static _ => Unreachable);
        Assert.Equal((1, 0d), (down.Requests, down.Points.Single().Value));
        var points = Send(store, Start.AddHours(5)).Points;
        Assert.Equal([(OtlpRequest.Nanoseconds(Start.AddHours(5).AddMinutes(-10)), 0d), (OtlpRequest.Nanoseconds(Start.AddHours(5)), 7d)],
            points.Select(static point => (point.Time, point.Value)));

        // The first refusal of a zero has another reason than a repeated one.
        store = new MetricStore(cumulative: true, 2000, Start);
        for (int i = 0; i < 2000; i++) store.Add(Metric("m" + i / 99, MetricKind.Histogram), 1, [new("a", i % 99), new("text", new string('x', 900))]);
        Assert.Equal(Refused, Send(store, Start.AddMinutes(1), backend: static _ => Refused).Problem);
        Assert.NotEmpty(store.Collect(Start.AddMinutes(2)));
    }

    [Fact]
    public void ADeltaIsSentOnce()
    {
        var store = new MetricStore(cumulative: false, 200, Start);
        store.Add(Metric("orders"), 7, []);
        store.Add(Metric("length", MetricKind.Gauge), 3, []);
        Send(store, Start.AddMinutes(1), cumulative: false, static _ => Unreachable);
        store.Add(Metric("orders"), 1, []);
        // A gauge has no temporality, and its last value is still right.
        Assert.Equal([("orders", 1d), ("length", 3d)], Send(store, Start.AddMinutes(2), cumulative: false).Points.Select(static point => (point.Name, point.Value)));
    }

    [Fact]
    public void RunsWithOneIdentityAddUpWhateverFails()
    {
        for (int seed = 0; seed < 200; seed++)
        {
            var random = new Random(seed);
            var model = new PrometheusModel();
            // A request that arrived without an answer and a new credential at the same time can count twice.
            bool loses = seed % 2 == 0;
            double total = 0;
            var now = Start;
            for (int run = 0; run < 4; run++)
            {
                var store = new MetricStore(cumulative: true, 5, now);
                int exports = random.Next(1, 7);
                for (int export = 1; export <= exports; export++)
                {
                    for (int i = random.Next(6); i > 0; i--)
                    {
                        double value = random.Next(1, 20);
                        string text = "place " + random.Next(8);
                        store.Add(Metric("orders"), value, With("place", text), custom: true, random.Next(3) == 0 ? [text] : []);
                        total += value;
                    }
                    if (!loses && random.Next(4) == 0) store.Protect(static text => text);
                    now = now.AddMilliseconds(random.Next(0, 60_000));
                    // Values in the last request of a run have no second chance.
                    int failure = export == exports ? 0 : random.Next(4);
                    Send(store, now, backend: request => failure switch
                    {
                        1 => Unreachable,
                        2 when loses => model.Store(request) is var _ ? Unreachable : default,
                        _ => Prometheus(model)(request),
                    });
                    now = store.Exported;
                }
            }
            Assert.True(total == model.Increase("orders"), $"Seed {seed}: {total} and {model.Increase("orders")}");
        }
    }

    [Fact]
    public void TextThatANewCredentialAppearsInMovesToTheOverflowSeries()
    {
        var store = new MetricStore(cumulative: true, 200, Start);
        store.Add(Metric("m"), 1, With("place", "north"), custom: true);
        store.Add(Metric("m"), 2, With("place", "key-7"), custom: true);
        store.Add(Metric("m"), 4, With("place", "[cut]"), custom: true, ["[cut]"]);
        store.Add(Metric("m"), 8, With("type", "key-7"));
        store.Protect(static text => text.Replace("key-7", "***"));
        // The numbers of the other rows stay.
        Assert.Equal(["north=1", "key-7=8", "True=6"], Send(store, Start.AddMinutes(1)).Points.Where(static point => !point.IsBaseline)
            .Select(static point => $"{point.Attributes.Values.Single()}={point.Value}"));
        store.Add(Metric("m"), 1, With("place", "north"), custom: true);
        // Other rules apply now.
        store.Protect(static text => text, rebound: true);
        Assert.Equal(["True=7"], store.Collect(Start.AddMinutes(2))[0].Points.Select(static point => $"{point.Attributes[0].Value}={point.Totals.Sum}"));
    }

    // Super gives its own metrics their names, so a credential such as "activity" must not end them.
    [Fact]
    public void ANewCredentialInANameOrANumberDoesNotLeaveEither()
    {
        var store = new MetricStore(cumulative: false, 200, Start);
        store.Add(Metric("key-7"), 1, With("place", "north"), custom: true);
        store.Add(Metric("m"), 2, With("key-7", "x"), custom: true);
        store.Add(Metric("m"), 4, With("code", 4711L), custom: true);
        store.Add(Metric("m"), 8, With("code", 4712L), custom: true);
        store.Add(Metric("own.key-7") with { Description = "One of Super." }, 16, With("key-7", "y"), custom: true);
        store.Protect(static text => text.Contains("key-7") || text == "4711" ? "***" : text);
        Assert.Equal(["m code=4712: 8", "m otel.metric.overflow=True: 6", "own.key-7 key-7=y: 16"], store.Collect(Start.AddMinutes(1)).SelectMany(static metric =>
            metric.Points.Select(point => $"{metric.Instrument.Name} {point.Attributes[0].Key}={point.Attributes[0].Value}: {point.Totals.Sum}")));
        // Other rules apply now.
        store.Add(Metric("key-7"), 1, With("place", "north"), custom: true);
        store.Protect(static text => text.Replace("key-7", "***"), rebound: true);
        Assert.Empty(store.Collect(Start.AddMinutes(2)));
    }

    [Fact]
    public void ASeriesThatANewCredentialEndedCanBeginAgain()
    {
        const string text = "Configuration details withheld.";
        var model = new PrometheusModel();
        var store = new MetricStore(cumulative: true, 200, Start);
        store.Add(Metric("orders"), 10, With("note", text), custom: true, [text]);
        Assert.Null(Send(store, Start.AddMinutes(1), backend: Prometheus(model)).Problem.Error);
        store.Protect(static value => value);
        store.Add(Metric("orders"), 3, With("note", text), custom: true, [text]);
        Assert.Null(Send(store, Start.AddMinutes(1), backend: Prometheus(model)).Problem.Error);
        Assert.Equal(13, model.Increase("orders"));

        // What has not arrived goes to the overflow series, and only that.
        store.Add(Metric("orders"), 4, With("note", text), custom: true, [text]);
        Send(store, Start.AddMinutes(3), backend: static _ => Unreachable);
        store.Protect(static value => value);
        Assert.Null(Send(store, Start.AddMinutes(4), backend: Prometheus(model)).Problem.Error);
        Assert.Equal((17, 4), ((int)model.Increase("orders"), (int)model.Increase("orders", Overflow)));
    }

    internal static void InFolder(Action<string> test)
    {
        var (folder, previous) = (Directory.CreateTempSubdirectory("super-slots-"), MetricSlot.Folder);
        MetricSlot.Folder = Path.Combine(folder.FullName, "New", "Slots");
        try { test(MetricSlot.Folder); }
        finally
        {
            MetricSlot.Folder = previous;
            folder.Delete(recursive: true);
        }
    }

    // The files are opened again for each slot, and the operating system compares open files and not processes. So the
    // locks work the same way between two processes.
    [Fact]
    public void RunsShareAnIdentityOneAfterAnotherButNeverAtTheSameTime() => InFolder(folder =>
    {
        var first = MetricSlot.Acquire();
        var second = MetricSlot.Acquire();
        Assert.Equal((0, 1), (first.Index, second.Index));
        Assert.NotEqual(first.Id, second.Id);
        // The next run starts after every value of this one, also if they end in the same millisecond or after the clock went back.
        var last = DateTime.UtcNow.AddMinutes(5);
        first.Release(last);
        var next = MetricSlot.Acquire();
        Assert.Equal((0, first.Id), (next.Index, next.Id));
        Assert.InRange(next.Start - last, TimeSpan.FromTicks(1), TimeSpan.FromMilliseconds(1));
        Assert.Equal(DateTimeKind.Utc, next.Start.Kind);
        // Nobody waits for a clock that was wrong by a year.
        next.Release(DateTime.UtcNow.AddYears(1));
        next = MetricSlot.Acquire();
        Assert.InRange(next.Start, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(1));
        next.Release(next.Start);
        second.Release(second.Start);

        // Text from someone else never becomes an attribute.
        File.WriteAllText(Path.Combine(folder, "00"), "=cmd|' /C calc'!A0 and much more text than an identity has, on one line of this file");
        next = MetricSlot.Acquire();
        Assert.True(Guid.TryParseExact(next.Id, "N", out _));
        Assert.NotEqual(first.Id, next.Id);
        next.Release(next.Start);
        next = MetricSlot.Acquire();
        next.Release(next.Start);
        Assert.Equal(["00", "01"], Directory.GetFiles(folder).Select(Path.GetFileName).Order());
        Assert.InRange(new FileInfo(Path.Combine(folder, "00")).Length, 33, 64);
    });

    [Fact]
    public void WithoutAFreeSlotOrAFolderTheIdentityIsRandom() => InFolder(folder =>
    {
        var taken = Enumerable.Range(0, MetricSlot.Count).Select(static _ => MetricSlot.Acquire()).ToArray();
        Assert.Equal(MetricSlot.Count, taken.Select(static slot => slot.Id).Distinct().Count());
        var (one, two) = (MetricSlot.Acquire(), MetricSlot.Acquire());
        Assert.Equal((null, null), (one.Index, two.Index));
        Assert.NotEqual(one.Id, two.Id);
        foreach (var slot in taken.Append(one)) slot.Release(slot.Start);

        // A file has the name of the folder.
        MetricSlot.Folder = Path.Combine(folder, "00");
        Assert.Null(MetricSlot.Acquire().Index);
    });

    [Fact]
    public void AConfiguredInstanceGetsTheUserAndTheNumberOfTheSlot() => InFolder(folder =>
    {
        var settings = SettingsTests.Read([("OTEL_EXPORTER_OTLP_ENDPOINT", "http://127.0.0.1:4318"),
            ("OTEL_RESOURCE_ATTRIBUTES", "service.instance.id=robot-7,team=finance")], signal: OtlpSignal.Metrics)!;
        string Instance(MetricSlot slot) => settings.Resource.ForMetrics(SettingsTests.Context(), slot).Single(static pair => pair.Key == "service.instance.id").Value;
        var slots = new List<MetricSlot> { MetricSlot.Acquire(), MetricSlot.Acquire() };
        // Every user of a computer has an own folder.
        MetricSlot.Folder = Path.Combine(folder, "Other user");
        slots.Add(MetricSlot.Acquire());
        var names = slots.Select(Instance).ToArray();
        Assert.All(names, static name => Assert.Matches("^robot-7-[0-9a-f]{8}-[0-9]$", name));
        Assert.Equal(3, names.Distinct().Count());
        foreach (var slot in slots) slot.Release(slot.Start);

        // A new container has no files yet, but the same folder.
        Directory.Delete(MetricSlot.Folder, recursive: true);
        var next = MetricSlot.Acquire();
        Assert.NotEqual(slots[2].Id, next.Id);
        Assert.Equal(names[2], Instance(next));
        next.Release(next.Start);

        MetricSlot.Folder = Path.Combine(folder, "00");
        next = MetricSlot.Acquire();
        Assert.Equal("robot-7-" + next.Id[..8], Instance(next));
    });
}
