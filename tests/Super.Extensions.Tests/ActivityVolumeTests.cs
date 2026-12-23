using System.Activities;
using System.Activities.Statements;
using System.Globalization;
using Xunit;

namespace Super.Extensions.Tests;

public sealed class ActivityVolumeTests
{
    [Fact]
    public void DefaultsHideNestedSequencesButKeepTheRoot()
    {
        var counts = Invoke(Nested(), "", ["first", "inside", "last", "root"]);
        Assert.Equal(1, counts.Filtered);
        Assert.Equal(0, counts.SampledOut);
    }

    [Fact]
    public void IncludeAndExcludeGlobsApplyBeforeBothQueuesEvenWhenTheRootIsHidden()
    {
        var counts = Invoke(Nested(), """
            {"include":["Super.Extensions.Tests.*Step"],"exclude":["*OtherStep"]}
            """, ["first", "inside"]);
        Assert.Equal(3, counts.Filtered);
    }

    [Fact]
    public void MaxDepthUsesTheDefinitionWithoutAHierarchySubscription()
    {
        var counts = Invoke(Nested(), """{"maxDepth":1,"exclude":[]}""", ["first", "container", "last", "root"]);
        Assert.Equal(1, counts.Filtered);
    }

    [Fact]
    public void TrackingHierarchyElsewhereDoesNotChangeTheDepthOfATrackedSubtree()
    {
        var tracked = Nested();
        var outer = new Sequence { Activities = { tracked } };
        using var producer = new Producer("relative");
        var settings = new DictionarySettingsReader(new()
        {
            [SuperExtensionsSettingKeys.VolumePolicy] = """{"maxDepth":1,"exclude":[]}"""
        });
        var observer = new WorkflowProfileTests.Observer { Events = WorkflowEvents.Hierarchy };
        new WorkflowInvoker(outer).UseSuperExtensions(tracked, [producer, observer], projectSettings: settings)
            .Invoke(TimeSpan.FromSeconds(15));
        Assert.NotEmpty(observer.Scheduled);
        Assert.Equal(["first", "container", "last", "root"], producer.Sink.Events.Select(item => item.Name));
    }

    [Fact]
    public void MinimumDurationKeepsTheRootEvenWhenEveryChildIsTooShort()
    {
        var counts = Invoke(Flat(), """{"minDurationMs":86400000}""", ["root"]);
        Assert.Equal(3, counts.Filtered);
    }

    [Theory]
    [InlineData("""{"minDurationMs":86400000,"slowest":0,"exclude":[]}""", new[] { "first", "inside", "container", "last", "root" })]
    [InlineData("""{"minDurationMs":86400000,"slowest":0}""", new[] { "first", "inside", "last", "root" })]
    [InlineData("""{"maxDepth":1,"exclude":[]}""", new[] { "first", "container", "last", "root" })]
    [InlineData("""{"defaultLevel":"Errors"}""", new string[0])]
    public void ARecordThatMustSurviveSamplingStillHonorsLevelTypeAndDepth(string policy, string[] expected)
    {
        var root = Nested();
        var observer = new RecordFilter();
        new WorkflowInvoker(root).UseSuperExtensions(root, [observer], projectSettings: new DictionarySettingsReader(new()
        {
            [SuperExtensionsSettingKeys.VolumePolicy] = policy
        })).Invoke(TimeSpan.FromSeconds(15));
        Assert.Equal(expected, observer.Allowed);
    }

    private sealed class RecordFilter : IActivityExtension
    {
        internal List<string> Allowed { get; } = [];
        public string Name => nameof(RecordFilter);
        public bool AppliesTo(Activity activity) => true;
        public void OnActivityClosed(ExtensionExecutionContext context)
        {
            if (RuntimeScope.Dispatcher!.AllowsRecord(context)) Allowed.Add(context.Activity.Name);
        }
    }

    [Fact]
    public void ActivityLevelsOverrideTheRunDefaultEvenForProducersThatIgnoreShouldEmit()
    {
        var counts = Invoke(Nested(), """{"defaultLevel":"Errors","successPercent":100,"exclude":[]}""",
            ["first", "inside"], """
            [
              {"displayName":"first","level":"Span"},
              {"displayName":"inside","level":"Span+Arguments","arguments":["Text"]},
              {"displayName":"container","level":"Summary"},
              {"displayName":"root","level":"Off"}
            ]
            """);
        Assert.Equal(3, counts.Filtered);
    }

    [Fact]
    public void SuccessAtZeroPercentKeepsOnlyTheRootWhenNoSlowestActivitiesAreRequested()
    {
        var counts = Invoke(Flat(), """{"slowest":0,"slowRunMs":0,"successPercent":0}""", ["root"]);
        Assert.Equal(3, counts.SampledOut);
        Assert.Equal(0, counts.Filtered);
        Assert.False(counts.Fallback);
    }

    [Fact]
    public void CaughtBusinessExceptionPromotesEligibleSiblingsWithoutFaultSubscriptions()
    {
        var root = new Sequence
        {
            DisplayName = "root",
            Activities =
            {
                new Step { DisplayName = "before" },
                new TryCatch
                {
                    DisplayName = "guard",
                    Try = new Reject { DisplayName = "declined" },
                    Catches =
                    {
                        new Catch<Exception>
                        {
                            Action = new ActivityAction<Exception> { Handler = new Step { DisplayName = "recover" } }
                        }
                    }
                },
                new Step { DisplayName = "after" }
            }
        };
        // The rejected activity misses the include list. Its fault still passes the Errors level.
        var counts = Invoke(root, """
            {"successPercent":0,"slowRunMs":0,"slowest":0,"include":["*Step","*Sequence"]}
            """, ["before", "declined", "recover", "after", "root"],
            """[{"displayName":"declined","level":"Errors"}]""");
        Assert.Equal(1, counts.Filtered); // the guard
        Assert.Equal(0, counts.SampledOut);
    }

    [Theory]
    [InlineData("""{"perJob":2}""")]
    [InlineData("""{"perMinute":2}""")]
    public void CapsReserveSpaceForTheRootAndChargeOncePerActivityInEachRun(string policy)
    {
        var root = Flat();
        var first = Invoke(root, policy, ["first", "root"]);
        var next = Invoke(root, policy, ["first", "root"]);
        Assert.NotSame(first, next);
        Assert.Equal(2, first.Limited);
        Assert.Equal(2, next.Limited);
    }

    [Theory]
    [InlineData("""{"bufferEvents":2,"fallbackPercent":0}""")]
    [InlineData("""{"bufferBytes":1,"fallbackPercent":0}""")]
    [InlineData("""{"bufferBytes":1024,"fallbackPercent":0}""")]
    public void OverflowDropsOrdinaryActivitiesOnlyOnceAcrossDestinations(string policy)
    {
        var counts = Invoke(Flat(), policy, ["root"]);
        Assert.True(counts.Fallback);
        Assert.Equal(3, counts.OverflowDropped);
        Assert.Equal(0, counts.Limited);
        Assert.Equal(0, counts.SampledOut);
    }

    [Fact]
    public void CrossingTheByteBudgetOnTheSecondSubmissionKeepsBothDestinationsInOrder()
    {
        // Each event costs under 1 KiB, but the pair exceeds it. Admit the already staged
        // snapshot together with the submission that triggers the switch to head sampling.
        var counts = Invoke(Flat(), """{"bufferBytes":1024,"fallbackPercent":100}""",
            ["first", "middle", "last", "root"]);
        Assert.True(counts.Fallback);
        Assert.Equal(0, counts.OverflowDropped);
    }

    [Fact]
    public void InvalidPolicyWithholdsEverySubmissionWithoutStoppingExecution()
    {
        var counts = Invoke(Flat(), """{"perJob":0}""", []);
        Assert.Equal(0, counts.Selected);
        Assert.Equal(4, counts.Filtered);
        Assert.False(counts.Fallback);
    }

    private static Sequence Flat() => new()
    {
        DisplayName = "root",
        Activities =
        {
            new Step { DisplayName = "first" },
            new Step { DisplayName = "middle" },
            new Step { DisplayName = "last" }
        }
    };

    private static Sequence Nested() => new()
    {
        DisplayName = "root",
        Activities =
        {
            new Step { DisplayName = "first" },
            new Sequence { DisplayName = "container", Activities = { new Step { DisplayName = "inside" } } },
            new OtherStep { DisplayName = "last" }
        }
    };

    private class Step : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) { }
    }

    private sealed class OtherStep : Step;

    private sealed class Reject : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) =>
            throw new UiPath.Core.BusinessRuleException("Order rejected");
    }

    private static ActivityVolumeStatistics Invoke(Activity root, string policy, string[] expected, string rules = "")
    {
        using var left = new Producer("Left");
        using var right = new Producer("Right");
        var settings = new DictionarySettingsReader(new()
        {
            [SuperExtensionsSettingKeys.VolumePolicy] = policy,
            [SuperExtensionsSettingKeys.ActivityRules] = rules
        });
        new WorkflowInvoker(root).UseSuperExtensions(root, [left, right], projectSettings: settings)
            .Invoke(TimeSpan.FromSeconds(15));

        Assert.NotEmpty(left.Offered);
        Assert.Equal(left.Offered, right.Offered);
        Assert.Same(left.Run, right.Run);
        var stats = left.Run.Volume;
        Assert.Equal(expected.Length, stats.Selected);
        Assert.Equal(left.Offered.Count, stats.Selected + stats.Filtered + stats.SampledOut + stats.Limited +
            stats.OverflowDropped + stats.Discarded);
        Assert.Equal(0, stats.PartialFlushes);
        Assert.Equal(0, stats.Discarded);
        foreach (var producer in new[] { left, right })
        {
            Assert.True(producer.Submitted);
            Assert.Equal(1, producer.Flushes);
            Assert.True(producer.Drained);
            Assert.Equal(expected, producer.Sink.Events.Select(e => e.Name));
            var original = producer.Offered.Where(e => expected.Contains(e.Name)).ToArray();
            Assert.Equal(original.Select(e => e.Time), producer.Sink.Events.Select(e => e.EventTime!.Value));
            Assert.Equal(original.Select(e => e.Number), producer.Sink.Events.Select(e => e.Properties["Record"]));
        }
        return stats;
    }

    // Both extensions submit every terminal record. Neither consults settings or requests workflow events.
    private sealed class Producer(string name) : IActivityExtension, IDisposable
    {
        public string Name => name;
        public bool AppliesTo(Activity activity) => true;
        public readonly List<(string Name, DateTime Time, string Number)> Offered = [];
        public readonly Destination Sink = new();
        public RunContext Run { get; private set; } = null!;
        public int Flushes { get; private set; }
        public bool Submitted { get; private set; } = true;
        public bool Drained { get; private set; }
        private SinkPipeline? _pipeline;

        public void OnActivityClosed(ExtensionExecutionContext context)
        {
            Run = context.Run;
            string number = context.RecordNumber.ToString(CultureInfo.InvariantCulture);
            Offered.Add((context.Activity.Name, context.EventTime, number));
            _pipeline ??= new SinkPipeline(Sink);
            Submitted &= _pipeline.TryEnqueue(new(context.Activity.Name, new Dictionary<string, string> { ["Record"] = number },
                context.EventTime));
            if (context.IsRoot) context.FlushOnCompletion(Flush);
        }

        private void Flush()
        {
            Flushes++;
            Drained = _pipeline!.Flush();
        }

        public void Dispose() => _pipeline?.Dispose();
    }

    private sealed class Destination : ISink
    {
        public readonly List<SinkEvent> Events = [];

        public ValueTask ExportAsync(IReadOnlyList<SinkEvent> batch, CancellationToken cancellationToken)
        {
            Events.AddRange(batch);
            return ValueTask.CompletedTask;
        }
    }
}
