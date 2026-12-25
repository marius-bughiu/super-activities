using System.Activities;
using System.Diagnostics;

namespace Super.Coordination.Activities;

/// <summary>One pass through a circuit. A job that tests the dependency keeps other jobs out until its body has ended.</summary>
internal sealed class CircuitRun(SharedState state, CircuitRules rules, TimeSpan lease, string activity, Func<Exception, bool> counts) : StateRun(state)
{
    private static readonly TimeSpan LeaveLimit = TimeSpan.FromSeconds(5);
    // The Robot ends a canceled job that takes longer than about three seconds to stop.
    private static readonly TimeSpan CancelLimit = TimeSpan.FromSeconds(2);

    private readonly SharedCircuit _circuit = new(state);
    private readonly string _job = Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _hurry = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // The branches of a body can ask at the same time.
    private readonly SemaphoreSlim _asking = new(1);
    private bool _newTest;
    private Task _renewing = Task.CompletedTask;

    internal CircuitRules Rules => rules;

    /// <summary>True when this body decides whether the circuit closes.</summary>
    internal bool IsTest { get; private set; }

    /// <summary>The state that this job brought about at its end.</summary>
    internal CircuitState? NewState { get; private set; }

    /// <summary>Why the server may not know how the body ended.</summary>
    internal string? Problem { get; private set; }

    private protected override Task EnterAsync(CancellationToken cancellation) => AdmitAsync(activity, cancellation);

    /// <summary>
    /// Throws <see cref="CircuitOpenException"/> when the dependency must not be called now. A scope in the body asks
    /// again after a wait, because the circuit can have opened in the meantime. This job can also become the one
    /// that tests.
    /// </summary>
    /// <param name="scope">Name of the scope that asks.</param>
    /// <param name="cancellation">Ends the wait for the server.</param>
    internal async Task AdmitAsync(string scope, CancellationToken cancellation)
    {
        await _asking.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            // An aborted workflow has already reported its end. Nobody would end another test.
            _stop.Token.ThrowIfCancellationRequested();
            var mine = false;
            var (circuit, test, now, asked) = await _circuit.ChangeAsync((circuit, now) =>
            {
                mine = circuit.Probe == _job;
                var test = !mine ? circuit.Test(_job, lease, now)
                    // The renewals of a running test are late if less than this is left.
                    : circuit.ProbeUntil - now < lease.TotalMilliseconds * 2 / 3 ? circuit.Renew(_job, lease, now) : null;
                // Set before the request. The server can start the test although its answer gets lost.
                IsTest = mine || test is not null;
                return test;
            }, cancellation).ConfigureAwait(false);
            if (IsTest)
            {
                // The server started its count later, so the lease lasts at least until this time.
                var end = asked + TimeSpan.FromMilliseconds((test ?? circuit).ProbeUntil - now);
                // The next renewal can take as long as this answer. If it came too late, another job could test as well.
                if (end - Clock.Now < lease / 2)
                    throw new CoordinationStoreException($"The server answered too slowly to keep other jobs out of the test of {Target}. Raise Lease duration.");
                if (!mine || _renewing.IsCompleted)
                {
                    // A test that this job has lost can still be about to notice it.
                    _renewing = Task.WhenAll(_renewing, RenewAsync(end - lease * 2 / 3));
                    _newTest = true;
                }
            }
            else if (circuit.GetState(now) is var found && found != CircuitState.Closed)
            {
                var time = circuit.GetRetryAfter(now);
                throw new CircuitOpenException($"'{scope}' did not run its body, because {Target} is open" +
                    $"{(found == CircuitState.HalfOpen ? " and another job tests it" : "")}. Try again in {CoordinationActivity.Seconds(time)} s.", time);
            }
        }
        finally { _asking.Release(); }
    }

    /// <summary>Reports that this job tests the dependency. It does so once per test.</summary>
    internal void ReportTest(NativeActivityContext context)
    {
        if (!_newTest) return;
        _newTest = false;
        CoordinationDiagnostics.Log(context, TraceEventType.Information, $"{activity} tests {Target} after its break.");
        CoordinationDiagnostics.Shared.Changed(Target, "half_open");
    }

    // A long body stays the only test. When its process ends, the next job can test after the lease.
    private async Task RenewAsync(TimeSpan due)
    {
        while (true)
        {
            // After a slow answer the next request follows at once.
            var pause = due - Clock.Now;
            await Clock.Delay(pause > TimeSpan.Zero ? pause : TimeSpan.Zero, _stop.Token).ConfigureAwait(false);
            due = Clock.Now + lease / 3;
            try
            {
                var (_, test, _, asked) = await _circuit.ChangeAsync((circuit, now) => circuit.Renew(_job, lease, now), _stop.Token).ConfigureAwait(false);
                if (test is null) return;
                due = asked + lease / 3;
            }
            // The next request can still be in time. If none is, another job may test as well, which does less
            // harm than stopping this body in the middle of its work.
            catch (CoordinationStoreException) { }
        }
    }

    private protected override async Task ReportEndAsync()
    {
        var reporting = ReportAsync();
        // A cancellation after the end of the body leaves the result as it is and only shortens the wait.
        if (!Canceled)
            await Clock.EndsWithin(Task.WhenAny(reporting, _hurry.Task), LeaveLimit - CancelLimit, CancellationToken.None).ConfigureAwait(false);
        if (!await Clock.EndsWithin(reporting, CancelLimit, CancellationToken.None).ConfigureAwait(false))
        {
            reporting.Forget();
            Problem = "The server did not answer in time.";
            return;
        }
        try { await reporting.ConfigureAwait(false); }
        catch (CoordinationStoreException ex) { Problem = ex.Message; }
        // The text of any other error could show the connection string.
        catch (Exception ex) { Problem = $"The request failed ({ex.GetType().Name})."; }
    }

    internal override void Hurry() => _hurry.TrySetResult();

    private async Task ReportAsync()
    {
        _stop.Cancel();
        // A test that the server is starting for a canceled job must still end.
        await _asking.WaitAsync().ConfigureAwait(false);
        _asking.Release();
        try { await _renewing.ConfigureAwait(false); }
        catch (Exception) { }

        Func<Circuit, long, Circuit?> change;
        if (!Canceled && Succeeded == false && counts(Failure!)) change = (circuit, now) => circuit.Fail(IsTest ? _job : null, rules, now);
        // Only a test has something else to report. A closed circuit does not count successes.
        else if (!IsTest) return;
        else if (!Canceled && Succeeded == true) change = (circuit, _) => circuit.Succeed(_job);
        else change = (circuit, _) => circuit.Release(_job);

        var (before, after, time, _) = await _circuit.ChangeAsync(change, CancellationToken.None, rules.Window).ConfigureAwait(false);
        if (after?.GetState(time) is { } state && state != before.GetState(time)) NewState = state;
    }
}
