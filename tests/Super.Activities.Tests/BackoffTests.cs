using Xunit;

namespace Super.Activities.Tests;

public sealed class BackoffTests
{
    [Fact]
    public void ExponentialStartsAtTheInitialDelayThenDoublesUntilCapped()
    {
        var delays = Enumerable.Range(1, 7).Select(retry =>
            Backoff.Next(BackoffStrategy.Exponential, retry, TimeSpan.FromSeconds(1),
                TimeSpan.FromSeconds(10), TimeSpan.Zero, Random.Shared).TotalSeconds);
        Assert.Equal(new double[] { 1, 2, 4, 8, 10, 10, 10 }, delays);
    }

    [Fact]
    public void FixedIsIndependentOfTheAttemptNumber()
    {
        var delay = TimeSpan.FromTicks(5);
        Assert.Equal(delay, Backoff.Next(BackoffStrategy.Fixed, int.MaxValue, delay,
            TimeSpan.MaxValue, delay, Random.Shared));
    }

    [Theory]
    [InlineData(BackoffStrategy.Fixed)]
    [InlineData(BackoffStrategy.Exponential)]
    public void ZeroDelayRemainsZero(BackoffStrategy strategy)
    {
        Assert.Equal(TimeSpan.Zero, Backoff.Next(strategy, int.MaxValue, TimeSpan.Zero,
            TimeSpan.MaxValue, TimeSpan.Zero, Random.Shared));
    }

    [Theory]
    [InlineData(62, 1L << 61)]
    [InlineData(63, 1L << 62)]
    [InlineData(64, long.MaxValue)]
    [InlineData(int.MaxValue, long.MaxValue)]
    public void ExponentialSaturatesBeforeTickOverflow(int retry, long expected)
    {
        Assert.Equal(expected, Backoff.Next(BackoffStrategy.Exponential, retry, TimeSpan.FromTicks(1),
            TimeSpan.MaxValue, TimeSpan.Zero, Random.Shared).Ticks);
    }

    [Theory]
    [InlineData(0, 0.5, 2)]
    [InlineData(3, 0.5, 5)]
    [InlineData(5, 0.0, 1)]
    [InlineData(9, 0.5, 10)]
    public void JitterUsesThePreviousDelayAndCapsAfterSampling(int previous, double fraction, int expected)
    {
        var delay = Backoff.Next(BackoffStrategy.DecorrelatedJitter, previous == 0 ? 1 : 4,
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(previous),
            new Sample(fraction));
        Assert.Equal(TimeSpan.FromSeconds(expected), delay);
    }

    [Fact]
    public void JitterHandlesTheFullTimeSpanRange()
    {
        var delay = Backoff.Next(BackoffStrategy.DecorrelatedJitter, 2, TimeSpan.FromTicks(1),
            TimeSpan.MaxValue, TimeSpan.MaxValue, new Sample(0.5));
        Assert.Equal(TimeSpan.MaxValue, delay);
    }

    [Theory]
    [InlineData((BackoffStrategy)999, 1, 1, 10, 0, "strategy")]
    [InlineData(BackoffStrategy.Fixed, 0, 1, 10, 0, "retryNumber")]
    [InlineData(BackoffStrategy.Exponential, -1, 1, 10, 0, "retryNumber")]
    [InlineData(BackoffStrategy.Fixed, 1, -1, 10, 0, "initialDelay")]
    [InlineData(BackoffStrategy.DecorrelatedJitter, 1, 0, 10, 0, "initialDelay")]
    [InlineData(BackoffStrategy.Exponential, 1, 1, 0, 0, "maxDelay")]
    [InlineData(BackoffStrategy.DecorrelatedJitter, 2, 1, 10, -1, "previousDelay")]
    [InlineData(BackoffStrategy.DecorrelatedJitter, 2, 2, 10, 1, "previousDelay")]
    [InlineData(BackoffStrategy.DecorrelatedJitter, 2, 1, 10, 11, "previousDelay")]
    public void InvalidSettingsIdentifyTheArgument(BackoffStrategy strategy, int retry, long initial,
        long max, long previous, string argument)
    {
        Assert.Throws<ArgumentOutOfRangeException>(argument, () => Backoff.Next(strategy, retry,
            TimeSpan.FromTicks(initial), TimeSpan.FromTicks(max), TimeSpan.FromTicks(previous), Random.Shared));
    }

    private sealed class Sample(double fraction) : Random
    {
        public override double NextDouble() => fraction;
    }
}
