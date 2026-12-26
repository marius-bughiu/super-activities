using System.Activities;
using System.Activities.Statements;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Super.Activities;
using Xunit;
using static Super.Coordination.Activities.Tests.Make;
using Activity = System.Activities.Activity;

namespace Super.Coordination.Activities.Tests;

public sealed class CircuitBreakerTests
{
    private readonly ManualClock _clock = new();
    private readonly TestServer _server;
    private readonly Robot _robot = Robot.Create();
    private readonly string _key = ResourceKey.Create("circuit", "invoices/api");
    private int _calls;

    public CircuitBreakerTests() => _server = new(_clock);

    private Job Start(Activity workflow) => new Job(workflow, _server, _robot.Runtime).Start();

    private Activity Works() => Step(() => Interlocked.Increment(ref _calls));

    private Activity Fails(Exception? error = null) => Step(() =>
    {
        Interlocked.Increment(ref _calls);
        throw error ?? new HttpRequestException("503");
    });

    private Activities.Circuit Stored => Activities.Circuit.Read(_server.Records.Ask(new(RecordOperation.Read, _key)).Outputs).Circuit;

    private async Task OpenCircuit()
    {
        await Start(Circuit(Fails(), threshold: 1)).Fails<HttpRequestException>();
        _calls = 0;
    }

    // Validate Data creates it, and its constructor is internal.
    private static DataValidationException Invalid() => (DataValidationException)Activator.CreateInstance(typeof(DataValidationException),
        BindingFlags.Instance | BindingFlags.NonPublic, null, ["Total is missing.", Array.Empty<DataValidationError>()], null)!;

    [Fact]
    public async Task AllRobotsStopAndOnlyOneTestsTheDependency()
    {
        using var redis = new FakeRedis { Records = new(_clock) };
        // Three robots, each with its own services and its own connection.
        var robots = Enumerable.Range(0, 3).Select(_ => new RedisServices(redis, _clock)).ToList();
        Job Run(int robot, Activity body)
        {
            var scope = Circuit(body);
            scope.Provider = CoordinationProvider.Redis;
            return new Job(scope, robots[robot]).Start();
        }

        // The failures of all robots count together.
        for (var robot = 0; robot < 3; robot++) await Run(robot, Fails()).Fails<HttpRequestException>();
        Assert.Equal(3, _calls);
        for (var second = 0; second < 60; second += 20)
        {
            for (var robot = 0; robot < 3; robot++)
                Assert.Equal(TimeSpan.FromSeconds(60 - second), (await Run(robot, Works()).Fails<CircuitOpenException>()).RetryAfter);
            _clock.Sleep(20);
        }
        Assert.Equal(3, _calls);

        // All ask at the same moment after the break. One of them gets in and keeps the others out while it runs.
        var release = new TaskCompletionSource();
        var testing = robots.Select((_, robot) => Run(robot, Async(_ =>
        {
            Interlocked.Increment(ref _calls);
            return release.Task;
        }))).ToList();
        // A robot that lost the race pauses for a moment and looks again.
        while (testing.Count(job => job.Completed.IsCompleted) < 2)
        {
            await _clock.Advance(0.05);
            await Task.Delay(1);
        }
        // The step of the robot that got in can start after the others have given up.
        await ManualClock.Eventually(() => Volatile.Read(ref _calls) > 3);
        Assert.Equal(4, _calls);
        release.SetResult();
        var ends = await Task.WhenAll(testing.Select(job => job.Completed));
        Assert.Equal(2, ends.Count(end => end.TerminationException is CircuitOpenException { RetryAfter.TotalSeconds: > 0 and <= 30 }));
        Assert.Single(ends, end => end.CompletionState == ActivityInstanceState.Closed);

        for (var robot = 0; robot < 3; robot++) await Run(robot, Works()).Succeeds();
        Assert.Equal(7, _calls);
    }

    [Fact]
    public async Task FailedTestStartsAnotherBreak()
    {
        await OpenCircuit();
        _clock.Sleep(60);
        await Start(Circuit(Fails())).Fails<HttpRequestException>();
        Assert.Equal(TimeSpan.FromMinutes(1), (await Start(Circuit(Works())).Fails<CircuitOpenException>()).RetryAfter);
        Assert.Equal(1, _calls);
        Assert.Contains("because the test failed", _robot.Texts(TraceEventType.Warning).Last());
    }

    [Fact]
    public async Task LongTestKeepsItsPlaceAndADeadOneLosesIt()
    {
        await OpenCircuit();
        _clock.Sleep(60);
        var dead = false;
        var services = new CutServices(_server, () => dead);
        var tester = new Job(Circuit(Forever()), services).Start();
        // The test renews its lease for longer than the lease.
        for (var time = 0; time < 5; time++)
        {
            await _clock.Advance(10);
            // The next pause begins when the server has confirmed the test.
            await _clock.Parked();
            Assert.InRange((await Start(Circuit(Works())).Fails<CircuitOpenException>()).RetryAfter.TotalSeconds, 20, 30);
        }
        dead = true;
        await _clock.Advance(29);
        await Start(Circuit(Works())).Fails<CircuitOpenException>();
        await _clock.Advance(1);
        Assert.Equal(0, _calls);
        await Start(Circuit(Works())).Succeeds();
        Assert.Equal((1, CircuitState.Closed), (_calls, Stored.GetState(0)));
        tester.App.Abort();
    }

    [Theory]
    [InlineData(RecordOperation.Read)]
    [InlineData(RecordOperation.Swap)]
    public async Task SlowAnswerDoesNotStartATestThatAnotherJobCouldTakeOver(object operation)
    {
        await OpenCircuit();
        _clock.Sleep(60);
        SlowOnce((RecordOperation)operation, 3);
        var scope = Circuit(Works());
        scope.LeaseDuration = TimeSpan.FromSeconds(5);
        var error = await Start(scope).Fails<CoordinationStoreException>();
        Assert.Contains("answered too slowly", error.Message);
        Assert.Equal((0, ""), (_calls, Stored.Probe));
        // The next job need not wait for the end of the lease.
        await Start(Circuit(Works())).Succeeds();
        Assert.Equal(1, _calls);
    }

    [Fact]
    public async Task TestIsConfirmedAtOnceAfterASlowAnswer()
    {
        await OpenCircuit();
        _clock.Sleep(60);
        SlowOnce(RecordOperation.Swap, 2);
        var entered = new TaskCompletionSource();
        var scope = Circuit(Forever(entered.SetResult));
        scope.LeaseDuration = TimeSpan.FromSeconds(5);
        var job = Start(scope);
        await entered.Task.WaitAsync(Job.Limit);
        // The renewal ran without waiting for the clock, and the next one is due after a third of the lease.
        await _clock.Parked();
        _clock.Sleep(4);
        Assert.Equal(TimeSpan.FromSeconds(1), (await Start(Circuit(Works())).Fails<CircuitOpenException>()).RetryAfter);
        Assert.Equal(0, _calls);
        job.App.Cancel(Job.Limit);
        await job.IsCanceled();
    }

    // Lets the time pass during the next request of this kind.
    private void SlowOnce(RecordOperation operation, double seconds) => _server.Asking = request =>
    {
        if (request.Operation != operation) return Task.CompletedTask;
        _server.Asking = _ => Task.CompletedTask;
        _clock.Sleep(seconds);
        return Task.CompletedTask;
    };

    [Fact]
    public async Task TestThatWasNotConfirmedDuringAWaitIsConfirmedAfterIt()
    {
        await OpenCircuit();
        _clock.Sleep(60);
        await Start(Limit(Step(() => { }), permits: 1)).Succeeds();
        _clock.Sleep(5);
        var entered = new TaskCompletionSource();
        var job = Start(Circuit(Limit(Forever(entered.SetResult), permits: 1)));
        // One timer is for the permit after 55 seconds and the other one for the renewals.
        await _clock.Parked(2);
        _server.Asking = _ => throw new CoordinationStoreException("Redis did not answer.");
        await _clock.Advance(54, timers: 2);
        await _clock.Parked(2);
        _server.Asking = _ => Task.CompletedTask;
        await _clock.Advance(1, timers: 2);
        await entered.Task.WaitAsync(Job.Limit);
        Assert.Equal(TimeSpan.FromSeconds(30), (await Start(Circuit(Works())).Fails<CircuitOpenException>()).RetryAfter);
        Assert.Equal(0, _calls);
        job.App.Cancel(Job.Limit);
        await job.IsCanceled();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanceledOrAbortedTestMakesRoomAtOnce(bool abort)
    {
        await OpenCircuit();
        _clock.Sleep(60);
        var entered = new TaskCompletionSource();
        var job = Start(Circuit(Forever(entered.SetResult)));
        await entered.Task.WaitAsync(Job.Limit);
        if (abort) job.App.Abort();
        else
        {
            job.App.Cancel(Job.Limit);
            await job.IsCanceled();
        }
        await ManualClock.Eventually(() => Stored.Probe.Length == 0);
        Assert.Equal(CircuitState.HalfOpen, Stored.GetState((long)_clock.Now.TotalMilliseconds));
        await Start(Circuit(Works())).Succeeds();
    }

    [Fact]
    public async Task AbortWhileTheClosingStepRunsReportsNothingTwice()
    {
        var (reports, reporting, answer) = (0, new TaskCompletionSource(), new TaskCompletionSource());
        _server.Asking = request =>
        {
            if (request.Operation != RecordOperation.Swap) return Task.CompletedTask;
            Interlocked.Increment(ref reports);
            reporting.TrySetResult();
            return answer.Task;
        };
        var job = Start(Circuit(Fails(), threshold: 2));
        await reporting.Task.WaitAsync(Job.Limit);
        job.App.Abort();
        await Assert.ThrowsAsync<WorkflowApplicationAbortedException>(() => job.Completed);
        answer.SetResult();
        await ManualClock.Eventually(() => Stored.Failures.Length > 0 && _server.AllClosed);
        // Two failures would open the circuit.
        Assert.Equal((1, CircuitState.Closed), (reports, Stored.GetState((long)_clock.Now.TotalMilliseconds)));
    }

    [Fact]
    public async Task TestThatStartsAfterTheCancellationIsReleased()
    {
        await OpenCircuit();
        _clock.Sleep(60);
        var (asked, answer) = (new TaskCompletionSource(), new TaskCompletionSource());
        _server.Asking = request =>
        {
            if (request.Operation != RecordOperation.Swap || asked.Task.IsCompleted) return Task.CompletedTask;
            asked.SetResult();
            return answer.Task;
        };
        var job = Start(Circuit(Works()));
        await asked.Task.WaitAsync(Job.Limit);
        job.App.Cancel(Job.Limit);
        // Closing waits for the answer for up to two seconds.
        await _clock.Parked();
        answer.SetResult();
        await job.IsCanceled();
        await ManualClock.Eventually(() => Stored.Probe.Length == 0 && _server.AllClosed);
        Assert.Equal(0, _calls);
        await Start(Circuit(Works())).Succeeds();
    }

    [Fact]
    public async Task TestWithoutAVerdictLeavesTheCircuitHalfOpen()
    {
        await OpenCircuit();
        _clock.Sleep(60);
        // A business exception says nothing about the dependency.
        await Start(Circuit(Fails(Invalid()))).Fails<DataValidationException>();
        Assert.Equal((CircuitState.HalfOpen, ""), (Stored.GetState((long)_clock.Now.TotalMilliseconds), Stored.Probe));
        await Start(Circuit(Works())).Succeeds();
        Assert.Equal(CircuitState.Closed, Stored.GetState(0));
    }

    [Fact]
    public async Task ClosedCircuitCostsOneRequest()
    {
        var requests = new List<RecordOperation>();
        _server.Asking = request =>
        {
            requests.Add(request.Operation);
            return Task.CompletedTask;
        };
        await Start(Circuit(Works())).Succeeds();
        Assert.Equal([RecordOperation.Read], requests);
        Assert.Empty(_robot.Lines);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task ManyFailuresAtOnceOpenTheCircuitOnce()
    {
        // The jobs replace each other's state and pause before they try again.
        var server = new TestServer();
        var (running, all) = (0, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var body = () => Async(async _ =>
        {
            // The jobs must not block their threads here, because the other tests need them too.
            if (Interlocked.Increment(ref running) == 8) all.SetResult();
            await all.Task;
            throw new HttpRequestException("503");
        });
        var ends = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => new Job(Circuit(body(), threshold: 8), server, _robot.Runtime).Start().Completed));
        Assert.All(ends, end => Assert.IsType<HttpRequestException>(end.TerminationException));
        Assert.Contains("because 8 bodies failed within 60 s", Assert.Single(_robot.Texts(TraceEventType.Warning)));
        await new Job(Circuit(Works()), server).Start().Fails<CircuitOpenException>();
    }

    [Fact]
    public async Task ExceptionTellsWhenToTryAgainAndNothingElse()
    {
        await OpenCircuit();
        _clock.Sleep(45);
        var error = await Start(Circuit(Works())).Fails<CircuitOpenException>();
        var name = ResourceKey.Short(_key);
        Assert.Equal(TimeSpan.FromSeconds(15), error.RetryAfter);
        Assert.Equal($"'Circuit Breaker Scope' did not run its body, because circuit {name} is open. Try again in 15 s.", error.Message);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("invoices", error.ToString());
        Assert.DoesNotContain("password", error.ToString());
        // Other packages know the exception by this name only.
        Assert.Equal("Super.Coordination.Activities.CircuitOpenException", error.GetType().FullName);
        Assert.Equal(0, _calls);
        Assert.Equal($"[Super.Coordination.Activities] Circuit Breaker Scope opened circuit {name} for 60 s, because a body failed.",
            Assert.Single(_robot.Texts(TraceEventType.Warning)));
    }

    [Fact]
    public async Task RetryWithBackoffStopsAtAnOpenCircuit()
    {
        RetryWithBackoff Retry(Activity body, string? retryOn = null)
        {
            var retry = new RetryWithBackoff { Body = Body(body), MaxAttempts = 10, InitialDelay = TimeSpan.FromMilliseconds(1), MaxDelay = TimeSpan.FromMilliseconds(1) };
            if (retryOn is not null) retry.RetryOn = retryOn;
            return retry;
        }
        // The third failure opens the circuit. The fourth attempt is the last one.
        var before = await Start(Retry(Circuit(Fails()))).Fails<CircuitOpenException>();
        Assert.Equal(3, _calls);
        Assert.Equal(TimeSpan.FromMinutes(1), before.RetryAfter);
        await Start(Retry(Circuit(Fails()), "System.Exception")).Fails<CircuitOpenException>();
        await Start(Retry(new TryCatch
        {
            Try = Circuit(Fails()),
            Catches = { new Catch<CircuitOpenException> { Action = Rethrow() } }
        })).Fails<InvalidOperationException>();
        Assert.Equal(3, _calls);
        // The open circuit also saves the permit of the rate limit inside.
        _server.Asking = request =>
        {
            Assert.Equal(RecordOperation.Read, request.Operation);
            return Task.CompletedTask;
        };
        await Start(Circuit(Limit(Works()))).Fails<CircuitOpenException>();

        static ActivityAction<CircuitOpenException> Rethrow()
        {
            var caught = new DelegateInArgument<CircuitOpenException>();
            return new()
            {
                Argument = caught,
                Handler = new Throw { Exception = new InArgument<Exception>(context => new InvalidOperationException("Wrapped", caught.Get(context))) }
            };
        }
    }

    [Fact]
    public async Task JobsThatWaitForAPermitDoNotCallWhileTheCircuitIsOpen()
    {
        using var redis = new FakeRedis { Records = new(_clock) };
        Job Run(Activity body)
        {
            var limit = Limit(body);
            var circuit = Circuit(limit);
            (limit.Provider, circuit.Provider) = (CoordinationProvider.Redis, CoordinationProvider.Redis);
            return new Job(circuit, new RedisServices(redis, _clock), _robot.Runtime).Start();
        }
        for (var permit = 0; permit < 10; permit++) await Run(Step(() => { })).Succeeds();
        // The circuit is closed when these jobs enter. Their start times are six seconds apart.
        var release = new TaskCompletionSource();
        var jobs = new List<Job>();
        for (var job = 1; job <= 14; job++)
        {
            jobs.Add(Run(job < 13 ? Fails() : Async(_ =>
            {
                Interlocked.Increment(ref _calls);
                return release.Task;
            })));
            await _clock.Parked(job);
        }

        for (var job = 0; job < 12; job++)
        {
            await _clock.Advance(6, timers: 14 - job);
            // The third failure opens the circuit after 18 seconds.
            if (job < 3) await jobs[job].Fails<HttpRequestException>();
            else
            {
                var error = await jobs[job].Fails<CircuitOpenException>();
                Assert.Equal(TimeSpan.FromSeconds(60 - 6 * (job - 2)), error.RetryAfter);
                Assert.StartsWith("'Rate Limit Scope' did not run its body, because circuit", error.Message);
            }
        }
        Assert.Equal(3, _calls);

        // The break has ended when the next one starts, so this job tests and keeps the last one out.
        await _clock.Advance(6, timers: 2);
        await ManualClock.Eventually(() => Volatile.Read(ref _calls) == 4);
        await _clock.Advance(6, timers: 2);
        Assert.Contains("another job tests it", (await jobs[13].Fails<CircuitOpenException>()).Message);
        release.SetResult();
        await jobs[12].Succeeds();
        Assert.Equal(4, _calls);
        var name = ResourceKey.Short(_key);
        Assert.Equal([$"Circuit Breaker Scope tests circuit {name} after its break.", $"Circuit Breaker Scope closed circuit {name}, because the test succeeded."],
            _robot.Texts(TraceEventType.Information).Where(line => !line.Contains("waits")).Select(line => line.Split("] ")[1]));
    }

    [Fact]
    public async Task TestThatWaitsForPermitsCoversTheWholeBody()
    {
        await OpenCircuit();
        _clock.Sleep(60);
        await Start(Limit(Step(() => { }), permits: 1)).Succeeds();
        // The test renews its lease, and both branches wait. The first one asks after one minute and the second one after two.
        var job = Start(Circuit(new System.Activities.Statements.Parallel { Branches = { Limit(Works(), permits: 1), Limit(Works(), permits: 1) } }));
        await _clock.Advance(60, timers: 3);
        await _clock.Advance(60, timers: 2);
        await job.Succeeds();
        Assert.Equal((2, CircuitState.Closed), (_calls, Stored.GetState(0)));
        Assert.Single(_robot.Texts(TraceEventType.Information), line => line.Contains("tests circuit"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TestThatStartsAfterAWaitIsReleased(bool abort)
    {
        await Start(Limit(Step(() => { }), permits: 1)).Succeeds();
        var job = Start(Circuit(Limit(Works(), permits: 1)));
        await _clock.Parked();
        // The break of this circuit ends together with the wait.
        await OpenCircuit();
        var (asked, answer) = (new TaskCompletionSource(), new TaskCompletionSource());
        _server.Asking = request =>
        {
            if (request.Operation != RecordOperation.Swap || asked.Task.IsCompleted) return Task.CompletedTask;
            asked.SetResult();
            return answer.Task;
        };
        await _clock.Advance(60);
        await asked.Task.WaitAsync(Job.Limit);
        if (abort) job.App.Abort();
        else job.App.Cancel(Job.Limit);
        // Closing waits for the answer.
        await _clock.Parked();
        answer.SetResult();
        if (!abort) await job.IsCanceled();
        await ManualClock.Eventually(() => Stored.Probe.Length == 0 && _server.AllClosed);
        Assert.Equal((0, CircuitState.HalfOpen), (_calls, Stored.GetState((long)_clock.Now.TotalMilliseconds)));
    }

    [Fact]
    public async Task ServerFailureAfterAWaitStopsTheScope()
    {
        await Start(Limit(Step(() => { }), permits: 1)).Succeeds();
        var job = Start(Circuit(Limit(Works(), permits: 1)));
        await _clock.Parked();
        _server.Asking = _ => throw new CoordinationStoreException("Redis did not answer.");
        await _clock.Advance(60);
        await job.Fails<CoordinationStoreException>();
        Assert.Equal(0, _calls);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task RetryWithBackoffWaitsForTheNextPermit()
    {
        var real = new TestServer();
        var limit = Limit(Works(), permits: 10, wait: 0);
        (limit.Burst, limit.Interval) = (1, TimeSpan.FromSeconds(1));
        var retry = () => new RetryWithBackoff { Body = Body(limit), MaxAttempts = 50, InitialDelay = TimeSpan.FromMilliseconds(50), MaxDelay = TimeSpan.FromMilliseconds(100) };
        await new Job(new Sequence { Activities = { retry() } }, real).Start().Succeeds();
        await new Job(new Sequence { Activities = { retry() } }, real).Start().Succeeds();
        Assert.Equal(2, _calls);
    }

    [Fact]
    public async Task ServerFailureBeforeTheBodyStopsTheScope()
    {
        _server.Asking = _ => throw new CoordinationStoreException("Redis did not answer.");
        await Start(Circuit(Works())).Fails<CoordinationStoreException>();
        Assert.Equal(0, _calls);
        Assert.True(_server.AllClosed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ServerFailureAfterTheBodyKeepsItsResult(bool hangs)
    {
        void Break() => _server.Asking = _ => hangs ? Task.Delay(Timeout.Infinite) : throw new CoordinationStoreException("Redis did not answer.");
        var job = Start(Circuit(Step(() =>
        {
            Break();
            throw new HttpRequestException("503");
        }), threshold: 1));
        if (hangs) await _clock.Advance(5);
        await job.Fails<HttpRequestException>();
        Assert.Contains($"could not tell circuit {ResourceKey.Short(_key)} how its body ended. {(hangs ? "The server did" : "Redis did")} not answer",
            Assert.Single(_robot.Texts(TraceEventType.Warning)));

        // A successful test must not fail the job either.
        _server.Asking = _ => Task.CompletedTask;
        await OpenCircuit();
        _clock.Sleep(60);
        var started = _clock.Started;
        job = Start(Circuit(Step(Break)));
        if (hangs)
        {
            // The first timer is for the renewal and the second one for the report.
            await ManualClock.Eventually(() => _clock.Started == started + 2);
            await _clock.Advance(5);
        }
        await job.Succeeds();
        _server.Asking = _ => Task.CompletedTask;
        Assert.Equal(CircuitState.HalfOpen, Stored.GetState((long)_clock.Now.TotalMilliseconds));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 2)]
    [InlineData(4, 1)]
    public async Task CancellationShortensAReportThatHasStarted(int before, int after)
    {
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.Asking = request => request.Operation == RecordOperation.Swap ? answer.Task : Task.CompletedTask;
        var job = Start(Circuit(Fails(), threshold: 1));
        await _clock.Parked();
        if (before > 0) await _clock.Advance(before);
        job.App.Cancel(Job.Limit);
        // The wait has two parts, and a cancellation skips the rest of the first one.
        await ManualClock.Eventually(() => _clock.Started == 2);
        Assert.False(job.Completed.IsCompleted);
        await _clock.Advance(after);
        await job.IsCanceled();
        // The report continues in the background with the result that the body had.
        Assert.Equal(CircuitState.Closed, Stored.GetState(0));
        answer.SetResult();
        await ManualClock.Eventually(() => Stored.OpenUntil > 0 && _server.AllClosed);
    }

    [Fact]
    public async Task GivesUpWhenOtherJobsKeepChangingTheCircuit()
    {
        var server = new TestServer();
        server.Asking = request =>
        {
            if (request.Operation == RecordOperation.Swap) server.Records.Ask(request with { Owner = $"{Guid.NewGuid()}" });
            return Task.CompletedTask;
        };
        var circuit = new SharedCircuit(new(new(CoordinationProvider.Redis, "circuit", _key), server.Open, server.Clock));
        var error = await Assert.ThrowsAsync<CoordinationStoreException>(() => circuit.ChangeAsync((_, _) => Activities.Circuit.Closed, default));
        Assert.Equal("Other jobs kept changing the circuit at the same time.", error.Message);
        Assert.True(server.AllClosed);
    }

    [Fact]
    public async Task CircuitOfOneJobNeedsNoServer()
    {
        CircuitBreakerScope Own(Activity body)
        {
            var scope = Circuit(body, threshold: 1);
            (scope.SharedBy, scope.ConnectionString) = (StateSharing.ThisJob, new());
            return scope;
        }
        var workflow = () => new Sequence
        {
            Activities = { new TryCatch { Try = Own(Fails()), Catches = { new Catch<HttpRequestException>() } }, Own(Works()) }
        };
        await Start(workflow()).Fails<CircuitOpenException>();
        // Another job in the same process does not see the circuit.
        _robot.JobId = Guid.NewGuid();
        await Start(Own(Works())).Succeeds();
        Assert.Equal(2, _calls);
        Assert.Empty(_server.Opened);
    }

    [Fact]
    public async Task GetAndResetWorkWithoutABody()
    {
        async Task<(CircuitState State, TimeSpan RetryAfter)> Get()
        {
            var outputs = new WorkflowInvoker(new GetCircuitState { Resource = "invoices/api", ConnectionString = Connected });
            outputs.Extensions.Add<CoordinationServices>(() => new TestServices(_server));
            var values = await Task.Run(() => outputs.Invoke());
            return ((CircuitState)values["State"], (TimeSpan)values["RetryAfter"]);
        }
        async Task<bool> Reset()
        {
            var job = new Job(new ResetCircuit { Resource = "invoices/api", ConnectionString = Connected }, _server, _robot.Runtime);
            return (bool)(await job.Start().Succeeds())["WasOpen"];
        }

        Assert.Equal((CircuitState.Closed, TimeSpan.Zero), await Get());
        Assert.False(await Reset());
        await Start(Circuit(Fails())).Fails<HttpRequestException>();
        Assert.False(await Reset());
        Assert.Empty(Stored.Failures);

        await OpenCircuit();
        _clock.Sleep(20);
        Assert.Equal((CircuitState.Open, TimeSpan.FromSeconds(40)), await Get());
        _clock.Sleep(40);
        // Asking does not start the test.
        Assert.Equal((CircuitState.HalfOpen, TimeSpan.Zero), await Get());
        Assert.Equal((CircuitState.HalfOpen, TimeSpan.Zero), await Get());
        _robot.Lines.Clear();
        Assert.True(await Reset());
        Assert.Equal((CircuitState.Closed, TimeSpan.Zero), await Get());
        Assert.Equal($"[Super.Coordination.Activities] Reset Circuit closed circuit {ResourceKey.Short(_key)}.", Assert.Single(_robot.Lines).Message);
        await Start(Circuit(Works())).Succeeds();
    }

    [Fact]
    public async Task ResetDuringATestIgnoresItsResult()
    {
        await OpenCircuit();
        _clock.Sleep(60);
        await Start(Circuit(new Sequence
        {
            Activities = { new ResetCircuit { Resource = "invoices/api", ConnectionString = Connected }, Fails() }
        })).Fails<HttpRequestException>();
        // The failure still counts, but it no longer decides alone.
        Assert.Equal((CircuitState.Closed, 1), (Stored.GetState(0), Stored.Failures.Length));
    }

    [Fact]
    public async Task GetCircuitStateStopsWhenItIsCanceled()
    {
        var asked = new TaskCompletionSource();
        _server.Asking = _ =>
        {
            asked.SetResult();
            return Task.Delay(Timeout.Infinite);
        };
        var job = Start(new GetCircuitState { Resource = "invoices/api", ConnectionString = Connected });
        await asked.Task.WaitAsync(Job.Limit);
        job.App.Cancel(Job.Limit);
        await job.IsCanceled();
        _server.Asking = _ => throw new CoordinationStoreException("No answer.");
        await Start(new GetCircuitState { Resource = "invoices/api", ConnectionString = Connected }).Fails<CoordinationStoreException>();
    }

    [Theory]
    [InlineData(CoordinationProvider.AzureBlob, true, "Azure Blob can keep locks but no limits or circuits.")]
    [InlineData(CoordinationProvider.Redis, false, "needs a Connection string unless only this job shares its state.")]
    public void MissingServerIsAMistakeInTheWorkflow(CoordinationProvider provider, bool connected, string message)
    {
        var connection = connected ? Connected : new InArgument<System.Security.SecureString>();
        Activity[] activities =
        [
            new RateLimitScope { Resource = "a", Provider = provider, ConnectionString = connection, Body = Body() },
            new CircuitBreakerScope { Resource = "a", Provider = provider, ConnectionString = connection, Body = Body() },
            new GetCircuitState { Resource = "a", Provider = provider, ConnectionString = connection },
            new ResetCircuit { Resource = "a", Provider = provider, ConnectionString = connection }
        ];
        Assert.All(activities, activity => Assert.Contains(message, Assert.Throws<InvalidWorkflowException>(() => Start(activity)).Message));
        Assert.Empty(_server.Opened);
    }

    public static TheoryData<string, Action<CircuitBreakerScope>> Mistakes => new()
    {
        { "resource name", scope => scope.Resource = "" },
        { "threshold", scope => scope.FailureThreshold = 0 },
        { "threshold", scope => scope.FailureThreshold = 101 },
        { "FailureWindow", scope => scope.FailureWindow = TimeSpan.Zero },
        { "BreakDuration", scope => scope.BreakDuration = TimeSpan.FromDays(2) },
        { "LeaseDuration", scope => scope.LeaseDuration = TimeSpan.FromSeconds(4) }
    };

    [Theory]
    [MemberData(nameof(Mistakes))]
    public async Task InvalidSettingsFailBeforeTheServerIsAsked(string message, Action<CircuitBreakerScope> mistake)
    {
        var scope = Circuit(Works());
        mistake(scope);
        var end = await Start(scope).Completed;
        Assert.Contains(message, Assert.IsAssignableFrom<ArgumentException>(end.TerminationException).Message);
        Assert.Empty(_server.Opened);
    }

    public static TheoryData<Exception, bool> Failures => new()
    {
        { new HttpRequestException("503"), true },
        { new TimeoutException(), true },
        { new InvalidOperationException("Outer", new IOException()), true },
        { new OperationCanceledException(), false },
        { new TaskCanceledException("The body stopped itself."), false },
        { new InvalidOperationException("Outer", new OperationCanceledException()), false },
        // HttpClient reports its own time limit like this.
        { new TaskCanceledException("", new TimeoutException()), true },
        { Invalid(), false },
        { new UiPath.Core.BusinessRuleException("No order."), false },
        { new AggregateException(new IOException(), new UiPath.Core.BusinessRuleException("No order.")), false },
        { new CircuitOpenException("", default), false },
        { new RateLimitExceededException("", default), false },
        { new CoordinationStoreException(""), false }
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void DefaultCountsProblemsOfTheDependency(Exception failure, bool counts)
    {
        Assert.Equal(counts, FailureFilter.Counts(failure, null, " "));
        // The names of the caller replace the default.
        Assert.False(FailureFilter.Counts(failure, "System.FormatException", null));
        Assert.True(FailureFilter.Counts(failure, "System.FormatException; System.Exception", null));
        Assert.False(FailureFilter.Counts(failure, "System.Exception", "System.Exception"));
    }

    [Fact]
    public async Task TimeLimitOfHttpClientCounts()
    {
        using var listener = new TcpListenerScope();
        using var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds(50) };
        var error = await Assert.ThrowsAnyAsync<Exception>(() => client.GetAsync(listener.Address));
        Assert.True(FailureFilter.Counts(error, null, null));
        // A canceled job does not count.
        using var cancel = new CancellationTokenSource(50);
        using var patient = new HttpClient();
        error = await Assert.ThrowsAnyAsync<Exception>(() => patient.GetAsync(listener.Address, cancel.Token));
        Assert.False(FailureFilter.Counts(error, null, null));
    }

    [Fact]
    public async Task NamedExceptionsDecideInAWorkflow()
    {
        var scope = Circuit(Fails(new FormatException()), threshold: 1);
        scope.CountOn = "System.Net.Http.HttpRequestException";
        await Start(scope).Fails<FormatException>();
        Assert.Equal(CircuitState.Closed, Stored.GetState(0));
        scope = Circuit(Fails(), threshold: 1);
        scope.NeverCountOn = "System.Net.Http.HttpRequestException";
        await Start(scope).Fails<HttpRequestException>();
        Assert.Equal(CircuitState.Closed, Stored.GetState(0));
    }

    /// <summary>A server that accepts requests and never answers.</summary>
    private sealed class TcpListenerScope : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        internal TcpListenerScope() => _listener.Start();
        internal Uri Address => new($"http://{_listener.LocalEndpoint}/");
        public void Dispose() => _listener.Stop();
    }

    /// <summary>A robot whose network fails at some point.</summary>
    private sealed class CutServices(TestServer server, Func<bool> cut) : CoordinationServices
    {
        internal override Clock Clock => server.Clock;
        internal override ICoordinationStore Open(CoordinationProvider provider, string connection) =>
            cut() ? throw new CoordinationStoreException("No network.") : server.Open();
    }
}
