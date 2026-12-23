using Xunit;

namespace Super.Coordination.Activities.Tests;

/// <summary>Waiting, renewal, loss and release without a workflow. Time moves only when a test moves it.</summary>
public sealed class LeaseSessionTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private readonly ManualClock _clock = new();
    private readonly TestServer _server;

    public LeaseSessionTests() => _server = new(_clock);

    private static CoordinationStoreException Outage => new("No answer.");

    private Task Late(double seconds)
    {
        _clock.Sleep(seconds);
        return Task.CompletedTask;
    }

    private async Task<LeaseSession> Acquire()
    {
        var session = _server.Session();
        Assert.True(await session.AcquireAsync(TimeSpan.Zero, default));
        return session;
    }

    [Fact]
    public async Task RenewsLongAfterTheFirstLeaseWouldHaveEnded()
    {
        var session = await Acquire();
        await _clock.Advance(100);
        Assert.True(session.IsHeld);
        Assert.InRange(_server.Renewals, 9, 10);
        Assert.Equal(1, _server.Holders);
        Assert.False(session.Lost.IsCompleted);

        Assert.True(await session.CloseAsync());
        Assert.Equal(0, _server.Holders);
        Assert.True(_server.AllClosed);
        Assert.False(session.IsHeld);
        Assert.False(session.Lost.IsCompleted);
    }

    [Fact]
    public async Task ReportsALeaseThatTheServerForgotAtTheNextRenewal()
    {
        var session = await Acquire();
        _server.Restart();
        await _clock.Advance(9);
        Assert.False(session.IsLost);
        await _clock.Advance(1);
        await session.Lost.WaitAsync(Limit);
        Assert.Equal((false, null), await session.EndAsync());
        Assert.True(_server.AllClosed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReportsTheLossBeforeTheServerAdmitsAnotherJob(bool hang)
    {
        var session = await Acquire();
        _server.Renewing = hang ? _ => new TaskCompletionSource().Task : _ => throw Outage;
        await _clock.Advance(26);
        Assert.False(session.IsLost);
        await _clock.Advance(1);
        await session.Lost.WaitAsync(Limit);

        // Three seconds remain until the server's own expiry.
        Assert.False(await _server.Session().AcquireAsync(TimeSpan.Zero, default));
        _clock.Sleep(3);
        Assert.True(await _server.Session().AcquireAsync(TimeSpan.Zero, default));
        Assert.False((await session.EndAsync()).Held);
    }

    [Fact]
    public async Task ShortLeaseLeavesTheBodyASecondToStop()
    {
        _server.Validity = TimeSpan.FromSeconds(5);
        _server.Interval = _server.Validity / 3;
        var session = await Acquire();
        _server.Renewing = _ => throw Outage;
        await _clock.Advance(3.9);
        Assert.False(session.IsLost);
        await _clock.Advance(0.1);
        Assert.True(session.IsLost);
        await session.Lost.WaitAsync(Limit);
        await session.CloseAsync();
    }

    [Fact]
    public async Task ShortOutageDoesNotEndTheLease()
    {
        var session = await Acquire();
        _server.Renewing = _ => throw Outage;
        await _clock.Advance(20);
        // One regular renewal, then one attempt per second.
        Assert.InRange(_server.Renewals, 9, 11);
        _server.Renewing = _ => Task.CompletedTask;
        await _clock.Advance(60);
        Assert.True(session.IsHeld);
        Assert.True((await session.EndAsync()).Held);
    }

    [Fact]
    public async Task CountsTheLeaseFromTheTimeBeforeTheRequest()
    {
        var session = await Acquire();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The server answers the first renewal late and the second one never.
        _server.Renewing = _ => _server.Renewals == 1 ? answer.Task : new TaskCompletionSource().Task;
        await _clock.Advance(10);
        await ManualClock.Eventually(() => _server.Renewals == 1);
        await _clock.Parked();
        // The answer takes 16 seconds. The server may have counted from the beginning of the request.
        _clock.Sleep(16);
        answer.SetResult();
        // The next renewal is overdue by then, so it does not wait for a third of the lease again.
        await ManualClock.Eventually(() => _server.Renewals == 2);
        await _clock.Parked();
        // The lease ends 27 seconds after the first request, not after its answer.
        _clock.Sleep(10.9);
        Assert.False(session.IsLost);
        _clock.Sleep(0.1);
        Assert.True(session.IsLost);
        await _clock.Advance(0);
        await session.Lost.WaitAsync(Limit);
        await session.CloseAsync();
    }

    [Fact]
    public async Task SlowGrantIsRenewedAtOnceAndNotReportedAsLost()
    {
        // The answer takes 18 of the 30 seconds. A renewal ten seconds after it would come too late.
        _server.Acquiring = _ => Late(18);
        var session = await Acquire();
        await _clock.Advance(60);
        Assert.True(session.IsHeld);
        Assert.InRange(_server.Renewals, 6, 7);
        Assert.True((await session.EndAsync()).Held);
    }

    [Fact]
    public async Task GrantThatTookAsLongAsTheLeaseIsNotUsed()
    {
        // Another job may have the lock by now. The body must not start without protection.
        _server.Acquiring = _ => Late(27);
        var session = _server.Session();
        var error = await Assert.ThrowsAsync<CoordinationStoreException>(() => session.AcquireAsync(TimeSpan.FromMinutes(5), default).WaitAsync(Limit));
        Assert.Contains("longer to answer than the lease lasts", error.Message);
        Assert.False(session.IsHeld);
        Assert.Equal((1, 0), (_server.Releases, _server.Holders));
        Assert.Equal((true, null), await session.EndAsync());
        Assert.Equal(1, _server.Releases);
    }

    [Fact]
    public async Task NoticesTheLossWithTheFirstTimerAfterTheMachineSlept()
    {
        var session = await Acquire();
        await _clock.Parked();
        _clock.Sleep(600);
        // Correct even before a timer runs.
        Assert.True(session.IsLost);
        Assert.False(session.IsHeld);
        Assert.False(session.Lost.IsCompleted);
        await _clock.Advance(0);
        await session.Lost.WaitAsync(Limit);
        Assert.False((await session.EndAsync()).Held);
    }

    [Fact]
    public async Task UnexpectedRenewalFailureCountsAsALossAtTheDeadline()
    {
        var session = await Acquire();
        _server.Renewing = _ => throw new InvalidOperationException("Driver bug.");
        await _clock.Advance(27);
        await session.Lost.WaitAsync(Limit);
        await session.CloseAsync();
    }

    [Fact]
    public async Task SlowConnectionDoesNotUseUpTheLease()
    {
        _server.Connecting = _ => Late(25);
        var session = await Acquire();
        Assert.False(session.IsLost);
        await _clock.Advance(26);
        Assert.True(session.IsHeld);
        await session.CloseAsync();
    }

    [Fact]
    public async Task OneAttemptWithoutAWait()
    {
        var holder = await Acquire();
        var session = _server.Session();
        Assert.False(await session.AcquireAsync(TimeSpan.Zero, default));
        Assert.Equal(1, session.Attempts);
        Assert.False(session.IsHeld);
        Assert.False(session.IsLost);
        Assert.True(await session.CloseAsync());
        Assert.True(await holder.CloseAsync());
        Assert.True(_server.AllClosed);
        Assert.Equal(1, _server.Releases);
    }

    [Fact]
    public async Task WaitsUntilTheHolderReleases()
    {
        var holder = await Acquire();
        var session = _server.Session();
        var waiting = session.AcquireAsync(TimeSpan.FromMinutes(5), default);
        await _clock.Advance(60, timers: 2);
        Assert.False(waiting.IsCompleted);
        // Pauses grow from a tenth of a second to at most two seconds.
        Assert.InRange(session.Attempts, 30, 80);
        await holder.CloseAsync();
        await _clock.Advance(LeaseSession.MaxPoll.TotalSeconds);
        Assert.True(await waiting.WaitAsync(Limit));
        await session.CloseAsync();
    }

    [Fact]
    public async Task GivesUpAtTheEndOfTheWait()
    {
        var holder = await Acquire();
        var session = _server.Session();
        var waiting = session.AcquireAsync(TimeSpan.FromSeconds(7), default);
        await _clock.Advance(6.9, timers: 2);
        Assert.False(waiting.IsCompleted);
        await _clock.Advance(0.1, timers: 2);
        Assert.False(await waiting.WaitAsync(Limit));
        await session.CloseAsync();
        await holder.CloseAsync();
    }

    [Fact]
    public async Task UnreachableServerFailsAtOnceInsteadOfWaiting()
    {
        _server.Connecting = _ => throw Outage;
        var session = _server.Session();
        await Assert.ThrowsAsync<CoordinationStoreException>(() => session.AcquireAsync(TimeSpan.FromMinutes(5), default).WaitAsync(Limit));
        Assert.Equal(1, session.Attempts);
        Assert.True(await session.CloseAsync());
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task WaitingJobOutlastsAnOutageButReportsOneThatLasts()
    {
        var holder = await Acquire();
        var session = _server.Session();
        Assert.False(await session.AcquireAsync(TimeSpan.Zero, default));
        _server.Acquiring = _ => throw Outage;
        var waiting = session.AcquireAsync(TimeSpan.FromMinutes(1), default);
        await _clock.Advance(20, timers: 2);
        Assert.False(waiting.IsCompleted);
        _server.Acquiring = _ => Task.CompletedTask;
        await holder.CloseAsync();
        await _clock.Advance(LeaseSession.MaxPoll.TotalSeconds);
        Assert.True(await waiting.WaitAsync(Limit));

        var late = _server.Session();
        Assert.False(await late.AcquireAsync(TimeSpan.Zero, default));
        _server.Acquiring = _ => throw Outage;
        waiting = late.AcquireAsync(TimeSpan.FromSeconds(5), default);
        await _clock.Advance(5, timers: 2);
        // Not "busy", because nobody knows.
        await Assert.ThrowsAsync<CoordinationStoreException>(() => waiting.WaitAsync(Limit));
        await late.CloseAsync();
        await session.CloseAsync();
    }

    [Fact]
    public async Task CancellationEndsTheWaitAndClosesTheStore()
    {
        var holder = await Acquire();
        var session = _server.Session();
        using var cancel = new CancellationTokenSource();
        var waiting = session.AcquireAsync(TimeSpan.FromMinutes(5), cancel.Token);
        await _clock.Parked(2);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Limit));
        Assert.True(await session.CloseAsync());
        await holder.CloseAsync();
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task FailureThatArrivesWithTheCancellationDoesNotReplaceIt()
    {
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.Acquiring = _ => answer.Task;
        using var cancel = new CancellationTokenSource();
        var run = new LeaseRun(new LeaseTarget(CoordinationProvider.Redis, "lock", "super:lock:0123456789abcdef"), _server.Session(), _clock);
        var asking = run.AskAsync(TimeSpan.Zero, cancel.Token);
        await ManualClock.Eventually(() => _server.Attempts == 1);
        // The callback that was added last runs first, so the failure is there before the wait is canceled.
        using var fail = cancel.Token.Register(() =>
        {
            answer.SetException(Outage);
            Task.WhenAny(asking).Wait(Limit);
        });
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking);
        Assert.Null(run.Failure);
        Assert.Equal((true, null), await run.Session.EndAsync());
    }

    [Fact]
    public async Task CloseReleasesAPermitThatWasWonAtTheSameTime()
    {
        // The server grants the request although the job stopped waiting for the answer.
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.Acquiring = _ => answer.Task;
        var session = _server.Session();
        var acquiring = session.AcquireAsync(TimeSpan.Zero, default);
        await ManualClock.Eventually(() => _server.Attempts == 1);
        var closing = session.CloseAsync();
        answer.SetResult();
        Assert.True(await acquiring.WaitAsync(Limit));
        Assert.True(await closing.WaitAsync(Limit));
        Assert.Equal(0, _server.Holders);
        Assert.Equal(1, _server.Releases);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task ClosedSessionCannotAcquire()
    {
        var session = _server.Session();
        await session.CloseAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.AcquireAsync(TimeSpan.Zero, default));
        Assert.Equal(0, _server.Attempts);
    }

    [Fact]
    public async Task ResultReplacesTheReleaseAndTheServerDecidesAboutIt()
    {
        var session = await Acquire();
        // By our own clock the lease is over, but nobody else has it.
        _clock.Sleep(40);
        Assert.True(session.IsLost);
        Assert.Equal((true, null), await session.EndAsync(() => Task.FromResult(true)));
        session = await Acquire();
        Assert.Equal((false, null), await session.EndAsync(() => Task.FromResult(false)));
        Assert.Equal(0, _server.Releases);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task HangingResultIsAbandonedWhenTheLeaseEnds()
    {
        var session = await Acquire();
        var (asked, answer) = (new TaskCompletionSource(), new TaskCompletionSource<bool>());
        var end = session.EndAsync(() =>
        {
            asked.SetResult();
            return answer.Task;
        });
        // The renewals have ended by then. Their timers would move the clock before the limit has started.
        await asked.Task.WaitAsync(Limit);
        await _clock.Advance(26.9);
        Assert.False(end.IsCompleted);
        await _clock.Advance(0.1);
        Assert.Equal((true, "The server did not answer in time."), await end.WaitAsync(Limit));
        answer.SetResult(true);
        await ManualClock.Eventually(() => _server.AllClosed);
    }

    [Fact]
    public async Task OnlyTheServerCanTellThatAResultCameTooLate()
    {
        var session = await Acquire();
        _clock.Sleep(40);
        Assert.Equal((true, "No answer."), await session.EndAsync(() => throw Outage));
        session = await Acquire();
        _clock.Sleep(40);
        var ending = session.EndAsync(() => new TaskCompletionSource<bool>().Task);
        await _clock.Advance(1.9);
        Assert.False(ending.IsCompleted);
        await _clock.Advance(0.1);
        Assert.Equal((true, "The server did not answer in time."), await ending.WaitAsync(Limit));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HurryLimitsTheWaitForAResultButNotTheAttempts(bool before)
    {
        var session = await Acquire();
        var (asked, answer) = (new TaskCompletionSource(), new TaskCompletionSource<bool>());
        if (before) session.Hurry();
        var ending = session.EndAsync(() =>
        {
            asked.SetResult();
            return answer.Task;
        });
        // From here on only the limit starts timers.
        await asked.Task.WaitAsync(Limit);
        if (!before)
        {
            await _clock.Advance(10);
            var timers = _clock.Started;
            session.Hurry();
            await ManualClock.Eventually(() => _clock.Started > timers);
        }
        await _clock.Advance(1.9);
        Assert.False(ending.IsCompleted);
        await _clock.Advance(0.1);
        Assert.Equal((true, "The server did not answer in time."), await ending.WaitAsync(Limit));
        Assert.False(_server.AllClosed);
        answer.SetResult(true);
        Assert.True(await session.CloseAsync().WaitAsync(Limit));
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task OnlyTheFirstCloseReleases()
    {
        var session = await Acquire();
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => session.CloseAsync())));
        Assert.All(results, Assert.True);
        Assert.Equal(1, _server.Releases);
    }

    [Fact]
    public async Task CloseWaitsForTheRunningRenewalWithoutCancelingIt()
    {
        var session = await Acquire();
        var renewal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = false;
        _server.Renewing = cancellation =>
        {
            cancellation.Register(() => canceled = true);
            return renewal.Task;
        };
        await _clock.Advance(10);
        await ManualClock.Eventually(() => _server.Renewals == 1);
        var closing = session.CloseAsync();
        await Task.Delay(50);
        Assert.Equal(0, _server.Releases);
        // A canceled request could break the connection that holds a SQL Server lock.
        Assert.False(canceled);
        renewal.SetResult();
        Assert.True(await closing.WaitAsync(Limit));
        Assert.Equal(1, _server.Releases);
        Assert.False(session.Lost.IsCompleted);
    }

    [Fact]
    public async Task FailedReleaseIsReportedWithoutThrowing()
    {
        var session = await Acquire();
        _server.Releasing = _ => throw Outage;
        Assert.Equal((true, "No answer."), await session.EndAsync());
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task UnexpectedReleaseFailureIsReportedByItsTypeOnly()
    {
        var session = await Acquire();
        _server.Releasing = _ => throw new TaskCanceledException("Text that could show the connection string.");
        Assert.Equal((true, "The request failed (TaskCanceledException)."), await session.EndAsync());
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task HangingReleaseIsLeftToTheBackgroundAfterTwoSeconds()
    {
        var session = await Acquire();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.Releasing = _ => answer.Task;
        var ending = session.EndAsync();
        await ManualClock.Eventually(() => _server.Releases == 1);
        await _clock.Advance(1.9);
        Assert.False(ending.IsCompleted);
        await _clock.Advance(0.1);
        var (held, problem) = await ending.WaitAsync(Limit);
        Assert.True(held);
        Assert.Equal("The server did not answer in time.", problem);
        Assert.False(_server.AllClosed);
        answer.SetResult();
        Assert.True(await session.CloseAsync().WaitAsync(Limit));
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task TwoPermitsAdmitExactlyTwoAndFreeThemOneByOne()
    {
        LeaseSession Semaphore() => _server.Session("super:semaphore:0123456789abcdef", 2);
        var sessions = Enumerable.Range(0, 5).Select(_ => Semaphore()).ToList();
        var entered = await Task.WhenAll(sessions.Select(session => session.AcquireAsync(TimeSpan.Zero, default)));
        Assert.Equal(2, entered.Count(won => won));
        var holder = sessions[Array.IndexOf(entered, true)];
        await holder.CloseAsync();
        Assert.True(await Semaphore().AcquireAsync(TimeSpan.Zero, default));
        Assert.False(await Semaphore().AcquireAsync(TimeSpan.Zero, default));
    }
}
