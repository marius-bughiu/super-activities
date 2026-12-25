using System.Globalization;

namespace Super.Coordination.Activities;

/// <summary>When a circuit opens and for how long.</summary>
internal sealed record CircuitRules(int Threshold, TimeSpan Window, TimeSpan Break);

/// <summary>
/// State of one circuit and the rules for changing it. All times are milliseconds on the clock of the server.
/// It is open or half-open while <see cref="OpenUntil"/> is set, and that time tells which of the two.
/// </summary>
internal sealed record Circuit(long OpenUntil, string Probe, long ProbeUntil, long[] Failures)
{
    // How long an open circuit is remembered after its break when no job tries it.
    private static readonly TimeSpan Forget = TimeSpan.FromDays(1);
    internal static readonly Circuit Closed = new(0, "", 0, []);

    private static Circuit Open(long until) => Closed with { OpenUntil = until };

    internal CircuitState GetState(long now) => OpenUntil == 0 ? CircuitState.Closed
        : now < OpenUntil ? CircuitState.Open : CircuitState.HalfOpen;

    /// <summary>Time until the next job may enter. Zero when it may do so now.</summary>
    internal TimeSpan GetRetryAfter(long now) =>
        TimeSpan.FromMilliseconds(Math.Max(0, Math.Max(OpenUntil, ProbeUntil) - now));

    /// <summary>Lets one job test the dependency after the break. Null when none is needed or another job does it.</summary>
    internal Circuit? Test(string job, TimeSpan lease, long now) =>
        GetState(now) == CircuitState.HalfOpen && ProbeUntil <= now ? this with { Probe = job, ProbeUntil = Add(now, lease) } : null;

    /// <summary>Keeps the test. Null when the circuit was reset or another job has taken over the test.</summary>
    internal Circuit? Renew(string job, TimeSpan lease, long now) => Probe == job ? this with { ProbeUntil = Add(now, lease) } : null;

    /// <summary>Ends a test without a result, so that the next job can start one at once.</summary>
    internal Circuit? Release(string job) => Probe == job ? this with { Probe = "", ProbeUntil = 0 } : null;

    internal Circuit? Succeed(string job) => Probe == job ? Closed : null;

    /// <summary>
    /// Counts a failure. Null when it changes nothing, because it comes from a body that started before the
    /// circuit opened. Without a test the job is null.
    /// </summary>
    internal Circuit? Fail(string? job, CircuitRules rules, long now)
    {
        if (OpenUntil != 0) return Probe == job ? Open(Add(now, rules.Break)) : null;
        long[] failures = [.. Failures.Where(time => time > Add(now, -rules.Window)), now];
        return failures.Length >= rules.Threshold ? Open(Add(now, rules.Break)) : this with { Failures = failures };
    }

    /// <summary>How long the server must keep this state. A closed circuit without failures is the same as none.</summary>
    internal TimeSpan GetRetention(TimeSpan window, long now) =>
        OpenUntil == 0 ? window + TimeSpan.FromMinutes(1) : GetRetryAfter(now) + Forget;

    private static long Add(long now, TimeSpan time) => now + (long)time.TotalMilliseconds;

    // All releases must be able to read this format. Older jobs share their circuits with newer ones.
    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"{OpenUntil}|{Probe}|{ProbeUntil}|{string.Join(',', Failures)}");

    /// <summary>Reads the answer to <see cref="RecordOperation.Read"/>, which is the time, the owner and the text above.</summary>
    internal static (long Now, string Owner, Circuit Circuit) Read(string? answer)
    {
        static long Number(string text) => long.Parse(text, CultureInfo.InvariantCulture);
        try
        {
            return answer!.Split('|') switch
            {
                [var now] => (Number(now), "", Closed),
                [var now, var owner, var until, var probe, var probeUntil, var failures] => (Number(now), owner,
                    new(Number(until), probe, Number(probeUntil), [.. failures.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Number)])),
                _ => throw new FormatException()
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or NullReferenceException)
        {
            throw new CoordinationStoreException("The stored circuit cannot be read. Another program or a newer version of this package wrote it.");
        }
    }
}
