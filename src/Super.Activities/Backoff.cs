namespace Super.Activities;

/// <summary>How to calculate the wait before another attempt.</summary>
public enum BackoffStrategy
{
    /// <summary>Wait the initial delay every time.</summary>
    Fixed,
    /// <summary>Start at the initial delay and double each wait up to the maximum.</summary>
    Exponential,
    /// <summary>Draw a wait between the initial delay and three times the previous wait, then cap it at the maximum.</summary>
    DecorrelatedJitter,
}

internal static class Backoff
{
    // Checks the settings once before the first attempt. Errors name the public property.
    internal static void Validate(BackoffStrategy strategy, TimeSpan initialDelay, TimeSpan maxDelay, bool requireDelay = false)
    {
        requireDelay |= strategy == BackoffStrategy.DecorrelatedJitter;
        if (initialDelay < TimeSpan.Zero || requireDelay && initialDelay == TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(RetryWithBackoff.InitialDelay));
        if (maxDelay < initialDelay) throw new ArgumentOutOfRangeException(nameof(RetryWithBackoff.MaxDelay));
        if (!Enum.IsDefined(strategy)) throw new ArgumentOutOfRangeException(nameof(RetryWithBackoff.Strategy));
    }

    // Retry 1 precedes attempt 2. A zero previous delay means no wait has been scheduled yet.
    internal static TimeSpan Next(BackoffStrategy strategy, int retryNumber, TimeSpan initialDelay,
        TimeSpan maxDelay, TimeSpan previousDelay, Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        if (retryNumber <= 0) throw new ArgumentOutOfRangeException(nameof(retryNumber));
        if (initialDelay < TimeSpan.Zero || strategy == BackoffStrategy.DecorrelatedJitter && initialDelay == TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(initialDelay));
        if (maxDelay < initialDelay) throw new ArgumentOutOfRangeException(nameof(maxDelay));
        if (previousDelay != TimeSpan.Zero && (previousDelay < initialDelay || previousDelay > maxDelay))
            throw new ArgumentOutOfRangeException(nameof(previousDelay));

        switch (strategy)
        {
            case BackoffStrategy.Fixed:
                return initialDelay;
            case BackoffStrategy.Exponential:
                // A positive delay reaches the cap in at most 63 doublings.
                long ticks = initialDelay.Ticks;
                while (ticks > 0 && --retryNumber > 0)
                {
                    if (ticks > maxDelay.Ticks / 2) return maxDelay;
                    ticks *= 2;
                }
                return TimeSpan.FromTicks(ticks);
            case BackoffStrategy.DecorrelatedJitter:
                // Sample before capping, as in the AWS decorrelated jitter model. Decimal
                // keeps three times even TimeSpan.MaxValue in range until the final clamp.
                long previous = previousDelay == TimeSpan.Zero ? initialDelay.Ticks : previousDelay.Ticks;
                decimal sample = initialDelay.Ticks + (3m * previous - initialDelay.Ticks) * (decimal)random.NextDouble();
                return TimeSpan.FromTicks((long)Math.Min(sample, maxDelay.Ticks));
            default:
                throw new ArgumentOutOfRangeException(nameof(strategy));
        }
    }
}
