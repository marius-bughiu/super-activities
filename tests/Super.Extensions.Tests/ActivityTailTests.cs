using Xunit;

namespace Super.Extensions.Tests;

public sealed class ActivityTailTests
{
    private readonly List<string> _sent = [];
    private long _now = 1_234;
    private int _rolls;

    private ActivityTail<string> Tail(string json, int roll = 99) =>
        new(VolumePolicy.Parse(json), _sent.Add, () => _now, () => { _rolls++; return roll; });

    private static void Add(ActivityTail<string> tail, string item, int? ms = 1,
        long bytes = 1, bool root = false, bool faulted = false) =>
        tail.Add(item, bytes, root, faulted, ms == null ? null : TimeSpan.FromMilliseconds(ms.Value));

    [Fact]
    public void SuccessfulRunRanksCompletedActivitiesAndPreservesOriginalOrderAndStableTies()
    {
        var tail = Tail("""{"slowest":2}""");
        Add(tail, "unknown", null);
        Add(tail, "short", 1);
        Add(tail, "earlier", 5);
        Add(tail, "fault", 100, faulted: true);
        Add(tail, "longest", 10);
        Add(tail, "later", 5);
        Add(tail, "root", 200, root: true);
        Assert.Empty(_sent);
        Assert.Equal(7, tail.BufferedCount);

        tail.Complete(false, TimeSpan.FromMilliseconds(200));

        Assert.Equal(["earlier", "fault", "longest", "root"], _sent);
        Assert.Equal(4, tail.Selected);
        Assert.Equal(3, tail.SampledOut);
        Assert.Equal(0, tail.Limited);
        Assert.Equal(0, tail.OverflowDropped);
        Assert.Equal(0, tail.BufferedBytes);
        Assert.Equal(0, tail.BufferedCount);
    }

    [Fact]
    public void ZeroDurationIsEligibleButMissingOrNegativeDurationsAreNotRanked()
    {
        var tail = Tail("{}");
        Add(tail, "unknown", null);
        Add(tail, "backwards", -1);
        Add(tail, "zero", 0);
        Add(tail, "root", null, root: true);
        tail.Complete(false, null);
        Assert.Equal(["zero", "root"], _sent);
        Assert.Equal(2, tail.SampledOut);
    }

    [Theory]
    [InlineData(true, false, 1, 99, true)]
    [InlineData(false, true, 1, 99, true)]
    [InlineData(false, false, 499, 99, false)]
    [InlineData(false, false, 500, 99, true)]
    [InlineData(false, false, 1, 24, true)]
    [InlineData(false, false, 1, 25, false)]
    public void OutcomeDurationOrOneRunWideDrawCanKeepTheEntireTail(
        bool failed, bool keep, int elapsed, int roll, bool full)
    {
        var tail = Tail("""{"successPercent":25,"slowRunMs":500,"slowest":0}""", roll);
        Add(tail, "work");
        if (keep) tail.KeepRun();
        Add(tail, "more work");
        Add(tail, "root", root: true);
        tail.Complete(failed, TimeSpan.FromMilliseconds(elapsed));
        tail.Complete(true, null);
        string[] expected = full ? ["work", "more work", "root"] : ["root"];
        Assert.Equal(expected, _sent);
        Assert.Equal(full ? 0 : 2, tail.SampledOut);
        Assert.Equal(1, _rolls);
    }

    [Theory]
    [InlineData(true, 10, "first,second,open,root")]
    [InlineData(true, 3, "first,second,open")]
    [InlineData(false, 10, "root")]
    public void WhatARunLeavesOpenFollowsAFullBuffer(bool failed, int perJob, string expected)
    {
        // The buffer has no free slot. An entry for an open activity would drop all of it.
        var tail = Tail($$"""{"bufferEvents":2,"slowest":0,"perJob":{{perJob}}}""");
        Add(tail, "first");
        Add(tail, "second");
        tail.Complete(failed, null, [("open", false), ("root", true)]);
        Assert.Equal(expected.Split(','), _sent);
        Assert.False(tail.Fallback);
        Assert.Equal((4 - _sent.Count, 0), (tail.SampledOut + tail.Limited, tail.OverflowDropped));
    }

    [Fact]
    public void DisablingSlowPromotionRetainsOnlyTheRootAtZeroPercentAndZeroSlowest()
    {
        var tail = Tail("""{"slowRunMs":0,"slowest":0,"successPercent":0}""", 0);
        Add(tail, "work");
        Add(tail, "root", root: true);
        tail.Complete(false, TimeSpan.FromDays(1));
        Assert.Equal(["root"], _sent);
    }

    [Fact]
    public void FullSuccessSamplingEmitsImmediatelyWithFixedMinuteAndJobCaps()
    {
        var tail = Tail("""{"successPercent":100,"perMinute":1,"perJob":3,"bufferBytes":1}""");
        Add(tail, "first", bytes: long.MaxValue);
        Assert.Equal(["first"], _sent);
        Assert.Equal(0, tail.BufferedCount);
        Assert.False(tail.Fallback);
        _now += 59_999;
        Add(tail, "same minute", faulted: true);
        _now += 1;
        Add(tail, "second");
        _now += 60_000;
        Add(tail, "third");
        _now += 180_000;
        Add(tail, "job limit", root: true);
        tail.Complete(true, null);
        Assert.Equal(["first", "second", "third"], _sent);
        Assert.Equal(3, tail.Selected);
        Assert.Equal(2, tail.Limited);
    }

    [Fact]
    public void BufferedFaultsAndRootsHavePriorityWithinTheHardCaps()
    {
        var tail = Tail("""{"perJob":2}""");
        Add(tail, "first");
        Add(tail, "fault", faulted: true);
        Add(tail, "next");
        Add(tail, "root", root: true);
        tail.Complete(true, null);
        Assert.Equal(["fault", "root"], _sent);
        Assert.Equal(2, tail.Limited);
        Assert.Equal(0, tail.SampledOut);
    }

    [Fact]
    public void AFullBufferSwitchesToHeadSamplingAndALateFaultCanOnlySaveFutureEvents()
    {
        var tail = Tail("""{"bufferEvents":2,"fallbackPercent":0}""", 0);
        Add(tail, "lost prefix");
        Add(tail, "fault", faulted: true);
        Assert.False(tail.Fallback);
        Add(tail, "crosses cap");
        Assert.True(tail.Fallback);
        Assert.Equal(["fault"], _sent);
        Assert.Equal(2, tail.OverflowDropped);
        Assert.Equal(0, tail.BufferedBytes);
        Add(tail, "also lost");
        Add(tail, "root", root: true);
        tail.KeepRun();
        Add(tail, "after promotion");
        tail.Complete(true, null);

        Assert.Equal(["fault", "root", "after promotion"], _sent);
        Assert.Equal(3, tail.Selected);
        Assert.Equal(3, tail.OverflowDropped);
        Assert.Equal(0, tail.BufferedCount);
        Assert.Equal(0, tail.SampledOut);
        Assert.Equal(0, tail.Limited);
    }

    [Theory]
    [InlineData(39, false, true)]
    [InlineData(40, false, false)]
    [InlineData(99, true, true)]
    public void ByteCapUsesTheSameHeadDecisionForPrefixAndSuffixWithoutArithmeticOverflow(
        int roll, bool keep, bool full)
    {
        var tail = Tail("""{"bufferBytes":8,"fallbackPercent":40}""", roll);
        Add(tail, "fits", bytes: 8);
        Assert.Equal(8, tail.BufferedBytes);
        if (keep) tail.KeepRun();
        Add(tail, "too large", bytes: long.MaxValue);
        Add(tail, "later");
        Assert.True(tail.Fallback);
        Assert.Equal(0, tail.BufferedBytes);
        Assert.Equal(full ? 3 : 0, tail.Selected);
        Assert.Equal(full ? 0 : 3, tail.OverflowDropped);
        Assert.Equal(1, _rolls);
        tail.Complete(false, null);
        string[] expected = full ? ["fits", "too large", "later"] : [];
        Assert.Equal(expected, _sent);
    }

    [Fact]
    public void FallbackReservesASlotForTheRootThatCrossesTheLimit()
    {
        var tail = Tail("""{"bufferEvents":1,"fallbackPercent":100,"perJob":1}""");
        Add(tail, "prefix");
        Add(tail, "root", root: true);
        Add(tail, "late fault", faulted: true);
        Assert.Equal(["root"], _sent);
        Assert.Equal(2, tail.Limited);
        Assert.Equal(0, tail.OverflowDropped);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IntervalFlushReservesTheLastSlotForTheActivityThatTriggeredIt(bool root)
    {
        var tail = Tail("""{"perJob":1,"flushIntervalMs":1}""");
        Add(tail, "ordinary");
        _now++;
        Add(tail, "required", root: root, faulted: !root);
        tail.Complete(false, null);
        Assert.Equal(["required"], _sent);
        Assert.Equal(1, tail.Limited);
    }

    [Fact]
    public void IntervalAndPersistenceFlushCompleteSegmentsWithoutResettingTheBudgets()
    {
        var tail = Tail("""{"flushIntervalMs":500,"bufferEvents":2,"slowest":0,"perMinute":3}""");
        Add(tail, "first");
        _now += 499;
        Add(tail, "second");
        Assert.Empty(_sent);
        _now++;
        Add(tail, "third");
        Assert.Equal(["first", "second"], _sent);
        Assert.False(tail.Fallback);
        Assert.Equal(1, tail.BufferedCount);
        Add(tail, "limited");
        tail.PartialFlush();
        tail.PartialFlush();
        Assert.Equal(2, tail.PartialFlushes);
        Assert.Equal(1, tail.Limited);
        Add(tail, "next interval");
        _now += 60_000;
        Add(tail, "root", root: true);
        tail.Complete(false, null);
        Assert.Equal(["first", "second", "third", "next interval", "root"], _sent);
        Assert.Equal(3, tail.PartialFlushes);
        Assert.Equal(0, tail.SampledOut);
    }

    [Fact]
    public void DiscardReleasesTheTailAndDoesNotReplayItDuringCleanup()
    {
        var tail = Tail("{}");
        Add(tail, "old binding", bytes: 42, root: true);
        tail.Discard();
        Add(tail, "late");
        tail.PartialFlush();
        tail.Complete(true, null);
        Assert.Empty(_sent);
        Assert.Equal(0, tail.BufferedCount);
        Assert.Equal(0, tail.BufferedBytes);
    }

    [Fact]
    public void NegativeCostsCannotCreateExtraBufferCapacity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Add(Tail("{}"), "invalid", bytes: -1));
    }
}
