using System.Activities;
using System.ComponentModel;

namespace Super.Coordination.Activities;

/// <summary>
/// Runs its body when a rate limit that several jobs share has a free permit. Every run uses up one permit,
/// also when the body fails or is canceled.
/// </summary>
[DisplayName(Name)]
[Description("Starts its body only as often as a limit that several jobs share allows.")]
public sealed class RateLimitScope : SharedStateScope
{
    internal const string PermitsDescription = "How many bodies may start per interval in the long run, from 1 to 100000. Use the same value in every workflow.";
    internal const string IntervalDescription = "Time for that many permits, from one second to one day. Permits come back one by one and not all at the end of it.";
    internal const string BurstDescription = "How many permits can be saved up while nobody uses them, up to Permits. Zero means Permits. Use 1 to space the starts evenly.";
    internal const string WaitTimeoutDescription = "Longest wait for a permit, up to one day. The scope fails at once when none becomes free in that time. Zero never waits.";
    private const string Name = "Rate Limit Scope";
    private const string Primitive = "limit";

    /// <summary>Creates a Rate Limit Scope activity.</summary>
    public RateLimitScope() => DisplayName = Name;

    /// <summary>Name that all jobs with the same limit share. It is case-sensitive.</summary>
    [RequiredArgument]
    [Description(SharedState.LimitDescription)]
    public InArgument<string> Resource { get; set; } = new();

    /// <summary>How many bodies may start per interval in the long run. Defaults to 10.</summary>
    [Description(PermitsDescription)]
    public InArgument<int> Permits { get; set; } = 10;

    /// <summary>Time for that many permits. Defaults to one minute. Permits come back one by one.</summary>
    [Description(IntervalDescription)]
    public InArgument<TimeSpan> Interval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>How many permits can be saved up while nobody uses them. Zero, the default, means Permits.</summary>
    [Description(BurstDescription)]
    public InArgument<int> Burst { get; set; } = 0;

    /// <summary>Longest wait for a permit. Defaults to five minutes. Zero never waits.</summary>
    [Description(WaitTimeoutDescription)]
    public InArgument<TimeSpan> WaitTimeout { get; set; } = TimeSpan.FromMinutes(5);

    private protected override StateRun Prepare(NativeActivityContext context)
    {
        var (permits, interval, burst, wait) = (Permits.Get(context), Interval.Get(context), Burst.Get(context), WaitTimeout.Get(context));
        var day = TimeSpan.FromDays(1);
        if (permits is < 1 or > 100_000) throw new ArgumentOutOfRangeException(nameof(Permits), "Use 1 to 100000 permits.");
        if (interval < TimeSpan.FromSeconds(1) || interval > day)
            throw new ArgumentOutOfRangeException(nameof(Interval), "Use an interval from one second to one day.");
        if (permits > interval.TotalMilliseconds)
            throw new ArgumentOutOfRangeException(nameof(Permits), "Use at most 1000 permits per second.");
        if (burst < 0 || burst > permits) throw new ArgumentOutOfRangeException(nameof(Burst), "Use a burst from 0 to the number of permits.");
        if (wait < TimeSpan.Zero || wait > day) throw new ArgumentOutOfRangeException(nameof(WaitTimeout), "Use a wait of up to one day.");
        // The servers count whole milliseconds. Rounding up never allows more than the limit.
        var spacing = TimeSpan.FromMilliseconds(Math.Ceiling(interval.TotalMilliseconds / permits));
        return new Run(Open(context, Primitive, Resource.Get(context)), DisplayName, spacing, spacing * (burst == 0 ? permits : burst), wait);
    }

    /// <summary>
    /// A token bucket. The server stores when the bucket will be full again. Each permit moves that time by the
    /// spacing, also into the future. A waiting job therefore gets its own start time with one request, in the
    /// order of the requests, and only sleeps until then.
    /// </summary>
    private sealed class Run(SharedState state, string activity, TimeSpan spacing, TimeSpan full, TimeSpan wait) : StateRun(state)
    {
        private readonly SharedState _state = state;

        private protected override async Task EnterAsync(CancellationToken cancellation)
        {
            await using var store = _state.Open();
            await store.ConnectAsync(cancellation).ConfigureAwait(false);
            var answer = await store.AskAsync(new(RecordOperation.Take, Target.Key, Time: spacing, Limit: full + wait), cancellation)
                .ConfigureAwait(false);
            if (!long.TryParse(answer.Outputs, out var ahead)) throw new CoordinationStoreException("The server did not answer the request for a permit.");
            // A bucket that will be full within this time has a permit now.
            var delay = TimeSpan.FromMilliseconds(ahead) - full;
            if (answer.State == RecordState.Changed) StartAt = Clock.Now + delay;
            else Failure = new RateLimitExceededException($"'{activity}' got no permit of {Target} within " +
                $"{CoordinationActivity.Seconds(wait)} s. The next one is free in {CoordinationActivity.Seconds(delay)} s.", delay);
        }
    }
}
