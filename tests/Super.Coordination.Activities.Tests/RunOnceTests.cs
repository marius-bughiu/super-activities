using System.Activities;
using System.Activities.Statements;
using System.Activities.Validation;
using System.Diagnostics;
using Xunit;
using static Super.Coordination.Activities.Tests.Make;
using Activity = System.Activities.Activity;

namespace Super.Coordination.Activities.Tests;

public sealed class RunOnceTests
{
    private readonly ManualClock _clock = new();
    private readonly TestServer _server;
    private readonly Robot _robot = Robot.Create();
    private int _bodies;

    public RunOnceTests() => _server = new(_clock);

    private Job Run(Activity workflow) => new Job(workflow, _server, _robot.Runtime).Start();

    private RunOnce Once(Activity? body = null, double wait = 0, string key = "INV-1/post") =>
        Ready(new RunOnce { Key = key, Body = Body(body ?? Step(() => _bodies++)) }, wait);

    private static string Target(string key = "INV-1/post") => "step " + ResourceKey.Short(ResourceKey.Create("step", "global:0::" + key));

    /// <summary>Another job claims the step.</summary>
    private async Task<Claim> Claimed(double seconds = 30)
    {
        var claim = new Claim(_server.Open(), ResourceKey.Create("step", "global:0::INV-1/post"), TimeSpan.FromSeconds(seconds));
        Assert.Equal(RecordState.Changed, (await claim.TryAsync(default)).State);
        return claim;
    }

    [Fact]
    public async Task SecondRunSkipsTheBodyAndLogsIt()
    {
        var skipped = new List<bool>();
        Sequence Workflow()
        {
            var flag = new Variable<bool>();
            var once = Once();
            once.Skipped = flag;
            return new Sequence { Variables = { flag }, Activities = { once, new Read<bool> { Value = flag, Then = skipped.Add } } };
        }
        await Run(Workflow()).Succeeds();
        Assert.Empty(_robot.Lines);
        await Run(Workflow()).Succeeds();
        Assert.Equal(1, _bodies);
        Assert.Equal([false, true], skipped);
        Assert.Equal([$"[Super.Coordination.Activities] Run Once skipped its body, because {Target()} is already done."],
            _robot.Lines.Select(line => line.Message));
        Assert.True(_server.AllClosed);
        // Only hashes reach the server.
        Assert.Matches("^super:step:[0-9a-f]{64}$", Assert.Single(_server.Records.Keys));

        await Run(Once(key: "INV-2/post")).Succeeds();
        Assert.Equal(2, _bodies);
    }

    [Fact]
    public async Task RunsAgainAfterItsRetention()
    {
        await Run(Once()).Succeeds();
        _clock.Sleep(TimeSpan.FromDays(29.9).TotalSeconds);
        await Run(Once()).Succeeds();
        Assert.Equal(1, _bodies);
        _clock.Sleep(TimeSpan.FromDays(0.2).TotalSeconds);
        var once = Once();
        once.Retention = TimeSpan.FromMinutes(1);
        await Run(once).Succeeds();
        Assert.Equal(2, _bodies);
        _clock.Sleep(61);
        await Run(Once()).Succeeds();
        Assert.Equal(3, _bodies);
    }

    [Fact]
    public async Task FailedBodyLeavesTheKeyRetryable()
    {
        var failure = new InvalidOperationException("Business failure.");
        Assert.Same(failure, await Run(Once(Step(() => throw failure))).Fails<InvalidOperationException>());
        Assert.Equal(0, _server.Records.Claims);
        Assert.True(_server.AllClosed);
        await Run(Once()).Succeeds();
        Assert.Equal(1, _bodies);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("abort")]
    public async Task StoppedBodyLeavesTheKeyRetryable(string how)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = Run(Once(Forever(started.SetResult)));
        await started.Task.WaitAsync(Job.Limit);
        Assert.Equal(1, _server.Records.Claims);
        if (how == "cancel")
        {
            job.App.Cancel(Job.Limit);
            await job.IsCanceled();
        }
        else job.App.Abort("Test");
        await ManualClock.Eventually(() => _server.AllClosed);
        await Run(Once()).Succeeds();
        Assert.Equal(1, _bodies);
    }

    [Fact]
    public async Task LiveClaimIsRenewedAndAnExpiredOneIsTakenOver()
    {
        // The first job stops responding right after its claim.
        var lost = await Claimed(seconds: 30);
        await Run(Once()).Fails<StepInProgressException>();
        _clock.Sleep(31);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = Run(Once(Async(_ =>
        {
            started.SetResult();
            return finish.Task;
        })));
        await started.Task.WaitAsync(Job.Limit);
        // The body takes much longer than one claim lasts.
        await _clock.Advance(300);
        Assert.Equal(1, _server.Records.Claims);
        // The first job wakes up. It can neither finish nor free the step of the second one.
        Assert.False(await lost.RenewAsync(default));
        Assert.False(await lost.CompleteAsync(TimeSpan.FromDays(1), null));
        Assert.False(await lost.ReleaseAsync(default));
        finish.SetResult();
        await job.Succeeds();
        await Run(Once()).Succeeds();
        Assert.Equal(0, _bodies);
    }

    [Fact]
    public async Task WaitingJobSkipsWhenTheOtherOneFinishes()
    {
        var other = await Claimed();
        var job = Run(Once(wait: 300));
        await _clock.Parked();
        await other.CompleteAsync(TimeSpan.FromDays(1), null);
        _clock.Sleep(1);
        await _clock.Advance(0);
        await job.Succeeds();
        Assert.Equal(0, _bodies);
        Assert.Collection(_robot.Texts(TraceEventType.Information),
            line => Assert.EndsWith($"Run Once waits up to 300 s for {Target()}.", line),
            line => Assert.EndsWith($"because {Target()} is already done.", line));
    }

    [Fact]
    public async Task WaitingJobRunsTheBodyWhenTheOtherOneFails()
    {
        var other = await Claimed();
        var job = Run(Once(wait: 300));
        await _clock.Parked();
        await other.ReleaseAsync(default);
        _clock.Sleep(1);
        await _clock.Advance(0);
        await job.Succeeds();
        Assert.Equal(1, _bodies);
    }

    [Fact]
    public async Task ThrowsWhenTheOtherJobIsStillWorkingAfterTheWait()
    {
        await Claimed();
        var job = Run(Once(wait: 3));
        await _clock.Advance(3);
        Assert.Equal($"'Run Once' cannot use {Target()}, because another job is working on it.",
            (await job.Fails<StepInProgressException>()).Message);
        Assert.Equal(0, _bodies);
        Assert.Equal(1, _server.Records.Claims);
    }

    [Fact]
    public async Task LostClaimCancelsTheBodyAndNeverRecordsIt()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = false;
        var job = Run(Once(Forever(started.SetResult, () => stopped = true)));
        await started.Task.WaitAsync(Job.Limit);
        _server.Records.Clear();
        await Claimed(seconds: 600);
        await _clock.Advance(10);
        Assert.StartsWith($"'Run Once' lost {Target()} ", (await job.Fails<LeaseLostException>()).Message);
        Assert.True(stopped);
        // The claim of the other job is untouched.
        Assert.Equal(1, _server.Records.Claims);
        Assert.Contains("lost step", Assert.Single(_robot.Texts(TraceEventType.Warning)));
    }

    [Fact]
    public async Task BodyThatEndsAfterATakeoverIsNoSuccess()
    {
        // The machine slept in a blocking step. The next request is the one that records the result.
        var job = Run(Once(Step(() =>
        {
            _clock.Sleep(31);
            Claimed(seconds: 600).GetAwaiter().GetResult();
        })));
        await job.Fails<LeaseLostException>();
        Assert.Equal(1, _server.Records.Claims);
    }

    [Fact]
    public async Task BodyThatEndsAfterItsClaimIsRecordedWhenNoOtherJobHasTheStep()
    {
        await Run(Once(Step(() =>
        {
            _bodies++;
            _clock.Sleep(31);
        }))).Succeeds();
        await Run(Once()).Succeeds();
        Assert.Equal(1, _bodies);
    }

    [Fact]
    public async Task RecordsTheResultWhenTheServerIsAwayForAMoment()
    {
        var failures = 3;
        _server.Asking = request => request.Operation == RecordOperation.Complete && failures-- > 0
            ? throw new CoordinationStoreException("No answer.") : Task.CompletedTask;
        var job = Run(Once());
        await ManualClock.Eventually(() => failures < 3);
        // The second timer limits the whole wait.
        await _clock.Advance(3, timers: 2);
        await job.Succeeds();
        Assert.Empty(_robot.Lines);
        await Run(Once()).Succeeds();
        Assert.Equal(1, _bodies);
    }

    [Fact]
    public async Task UnrecordedResultIsAnErrorInTheLogButDoesNotFailTheJob()
    {
        var asked = 0;
        _server.Asking = request => request.Operation == RecordOperation.Complete && ++asked > 0
            ? throw new CoordinationStoreException("No answer.") : Task.CompletedTask;
        var job = Run(Once());
        await ManualClock.Eventually(() => asked > 0);
        // A failed job would be repeated, and with it the side effect. This job trusts its claim for 27 seconds.
        await _clock.Advance(26, timers: 2);
        await job.Succeeds();
        Assert.Equal($"[Super.Coordination.Activities] Run Once finished {Target()} but could not record that. " +
            "No answer. The step can run again if this job is repeated.", Assert.Single(_robot.Texts(TraceEventType.Error)));
        // No release either. Another job must not start while this one may still have its result on the way.
        Assert.Equal(1, _server.Records.Claims);
        Assert.Equal(27, asked);
    }

    [Fact]
    public async Task OutageAfterABlockingStepOutlastedItsClaimDoesNotFailTheJob()
    {
        _server.Asking = request => request.Operation == RecordOperation.Claim
            ? Task.CompletedTask : throw new CoordinationStoreException("No answer.");
        // Nobody has said that another job entered. A failed job would repeat the finished step.
        await Run(Once(Step(() => _clock.Sleep(31)))).Succeeds();
        Assert.StartsWith($"[Super.Coordination.Activities] Run Once finished {Target()} but could not record that.",
            Assert.Single(_robot.Texts(TraceEventType.Error)));
        Assert.Empty(_robot.Texts(TraceEventType.Warning));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CanceledJobRecordsItsResultInTheBackground(bool inBody)
    {
        var (asked, away) = (0, true);
        _server.Asking = request => request.Operation == RecordOperation.Complete && ++asked > 0 && Volatile.Read(ref away)
            ? throw new CoordinationStoreException("No answer.") : Task.CompletedTask;
        Job? job = null;
        var once = Once(Step(() =>
        {
            _bodies++;
            if (inBody) job!.App.BeginCancel(null, null);
        }));
        // Long enough to fail this test if the job waited for the rest of its claim.
        once.LeaseDuration = TimeSpan.FromHours(1);
        job = new Job(once, _server, _robot.Runtime);
        job.Start();
        await ManualClock.Eventually(() => asked > 0);
        await _clock.Parked(2);
        if (!inBody)
        {
            var timers = _clock.Started;
            job.App.Cancel(Job.Limit);
            // The shorter limit starts.
            await ManualClock.Eventually(() => _clock.Started > timers);
        }
        await _clock.Advance(2, timers: 2);
        await job.IsCanceled();
        Assert.Contains("could not record that. The server did not answer in time.", Assert.Single(_robot.Texts(TraceEventType.Error)));

        // The attempt that was due at the limit has to fail first. Otherwise it succeeds and starts no other timer.
        await _clock.Parked();
        Volatile.Write(ref away, false);
        await _clock.Advance(1);
        await ManualClock.Eventually(() => _server.AllClosed);
        await Run(Once()).Succeeds();
        Assert.Equal(1, _bodies);
    }

    [Fact]
    public async Task UnreachableServerFailsWithoutRunningTheBody()
    {
        _server.Connecting = _ => throw new CoordinationStoreException("Cannot connect.");
        await Run(Once(wait: 300)).Fails<CoordinationStoreException>();
        Assert.Equal(0, _bodies);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClaimWithoutAnAnswerIsReleased(bool canceled)
    {
        var reached = false;
        Job? job = null;
        _server.Asking = request =>
        {
            if (request.Operation != RecordOperation.Claim || reached) return Task.CompletedTask;
            _server.Records.Ask(request);
            reached = true;
            if (canceled) job!.App.BeginCancel(null, null);
            throw canceled ? new OperationCanceledException() : new CoordinationStoreException("No answer.");
        };
        job = new Job(Once(), _server);
        job.Start();
        if (!canceled) await job.Fails<CoordinationStoreException>();
        await ManualClock.Eventually(() => reached && _server.AllClosed);
        Assert.Equal(0, _server.Records.Claims);
    }

    [Fact]
    public async Task NestedScopeWithTheSameKeyFailsInsteadOfWaitingForItself() =>
        Assert.Contains("would wait for its own job", (await Run(Once(Once(wait: 300))).Fails<InvalidOperationException>()).Message);

    [Fact]
    public async Task ScopeDecidesWhoSharesTheKey()
    {
        RunOnce Scoped(KeyScope scope, string? item = null)
        {
            var once = Once();
            once.KeyScope = scope;
            if (item is not null) once.QueueItem = item;
            return once;
        }
        // A retried item is a new item with the same reference, maybe in another job.
        await Run(Scoped(KeyScope.QueueItem, "INV-4711")).Succeeds();
        _robot.JobId = Guid.NewGuid();
        await Run(Scoped(KeyScope.QueueItem, "INV-4711")).Succeeds();
        Assert.Equal(1, _bodies);
        await Run(Scoped(KeyScope.QueueItem, "INV-4712")).Succeeds();
        await Run(Scoped(KeyScope.Global)).Succeeds();
        await Run(Scoped(KeyScope.Job)).Succeeds();
        Assert.Equal(4, _bodies);
        await Run(Scoped(KeyScope.Job)).Succeeds();
        Assert.Equal(4, _bodies);
        // A restarted job has another ID.
        _robot.JobId = Guid.NewGuid();
        await Run(Scoped(KeyScope.Job)).Succeeds();
        Assert.Equal(5, _bodies);

        _robot.JobId = Guid.Empty;
        Assert.Contains("did not report a job ID", (await Run(Scoped(KeyScope.Job)).Fails<InvalidOperationException>()).Message);
        Assert.Contains("needs a queue item", (await Run(Scoped(KeyScope.QueueItem, " ")).Fails<ArgumentException>()).Message);
    }

    [Theory]
    [InlineData("Key", "needs a key")]
    [InlineData("KeyScope", "Unknown key scope")]
    [InlineData("Retention", "one minute to 3650 days")]
    [InlineData("LongRetention", "one minute to 3650 days")]
    // Unlike a lock, a claim in SQL Server lasts for this time.
    [InlineData("LeaseDuration", "5 to 3600 seconds")]
    public async Task RejectsInvalidInputsBeforeContactingTheServer(string input, string message)
    {
        var once = Once();
        switch (input)
        {
            case "Key": once.Key = " "; break;
            case "KeyScope": once.KeyScope = (KeyScope)9; break;
            case "Retention": once.Retention = TimeSpan.FromSeconds(59); break;
            case "LongRetention": once.Retention = TimeSpan.FromDays(3651); break;
            default: once.LeaseDuration = TimeSpan.FromSeconds(4); break;
        }
        var end = await Run(once).Completed;
        Assert.Contains(message, Assert.IsAssignableFrom<ArgumentException>(end.TerminationException).Message);
        Assert.Empty(_server.Opened);
        Assert.Equal(0, _bodies);
    }

    public static TheoryData<Activity> Steps => new()
    {
        Ready(new RunOnce { Key = "a", Body = Body() }),
        new WasStepDone { Key = "a", ConnectionString = Connected },
        new MarkStepDone { Key = "a", ConnectionString = Connected },
        new ClearIdempotencyKey { Key = "a", ConnectionString = Connected }
    };

    [Theory]
    [MemberData(nameof(Steps))]
    public void ValidationNamesAnUnusableProviderOrScope(Activity activity)
    {
        dynamic step = activity;
        Assert.Empty(ActivityValidationServices.Validate(activity).Errors);
        step.Provider = CoordinationProvider.AzureBlob;
        Assert.Contains("Select SQL Server, PostgreSQL or Redis.", Assert.Single(ActivityValidationServices.Validate(new Sequence { Activities = { activity } }).Errors).Message);
        step.Provider = CoordinationProvider.PostgreSql;
        step.KeyScope = KeyScope.QueueItem;
        Assert.Contains("needs a Queue item", Assert.Single(ActivityValidationServices.Validate(new Sequence { Activities = { activity } }).Errors).Message);
    }

    /// <summary>One run with a variable for the outputs. The body can fill the dictionary or replace it.</summary>
    private async Task<Dictionary<string, object>?> RunWithOutputs(Action<Dictionary<string, object>>? fill, bool replace = false)
    {
        Dictionary<string, object>? result = null;
        var outputs = new Variable<Dictionary<string, object>>("outputs", _ => new Dictionary<string, object>());
        Activity body = replace
            ? new Assign<Dictionary<string, object>> { To = outputs, Value = new(_ => Filled(fill!)) }
            : new Read<Dictionary<string, object>> { Value = outputs, Then = values => (fill ?? throw new InvalidOperationException("Ran again."))(values) };
        var once = Once(body);
        once.Outputs = new InOutArgument<Dictionary<string, object>>(outputs);
        await Run(new Sequence
        {
            Variables = { outputs },
            Activities = { once, new Read<Dictionary<string, object>> { Value = outputs, Then = values => result = values } }
        }).Succeeds();
        return result;
    }

    private static Dictionary<string, object> Filled(Action<Dictionary<string, object>> fill)
    {
        var values = new Dictionary<string, object>();
        fill(values);
        return values;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SkippedStepReturnsTheStoredOutputs(bool replace)
    {
        void Fill(Dictionary<string, object> values) => (values["Document"], values["Total"]) = ("DOC-9", 12.50m);
        Assert.Equal(Filled(Fill), await RunWithOutputs(Fill, replace));
        Assert.Equal(Filled(Fill), await RunWithOutputs(null));
        Assert.DoesNotContain("DOC-9", string.Join('\n', _robot.Lines.Select(line => line.Message)));
    }

    [Fact]
    public async Task OutputsAreOffByDefaultAndTheirAbsenceIsLogged()
    {
        await Run(Once()).Succeeds();
        Assert.Empty((await RunWithOutputs(null))!);
        Assert.EndsWith("is already done. It has no stored outputs.", Assert.Single(_robot.Lines).Message);
    }

    [Fact]
    public async Task RefusedOutputFailsTheActivityButNotTheRecord()
    {
        var outputs = new Variable<Dictionary<string, object>>("outputs", _ => Values("Login", Secret("hidden")));
        var once = Once();
        once.Outputs = new InOutArgument<Dictionary<string, object>>(outputs);
        var error = await Run(new Sequence { Variables = { outputs }, Activities = { once } }).Fails<StepOutputException>();
        Assert.StartsWith("The output 'Login' has the type SecureString.", error.Message);
        // The side effect has happened, so the step must not run again.
        await Run(Once()).Succeeds();
        Assert.Equal(1, _bodies);
    }

    [Fact]
    public async Task RefusedOutputDoesNotFailAJobThatCannotRecordTheStep()
    {
        var outputs = new Variable<Dictionary<string, object>>("outputs", _ => Values("Login", Secret("hidden")));
        var once = Once(Step(() => _clock.Sleep(31)));
        once.Outputs = new InOutArgument<Dictionary<string, object>>(outputs);
        _server.Asking = request => request.Operation == RecordOperation.Claim
            ? Task.CompletedTask : throw new CoordinationStoreException("No answer.");
        // A failed job would be repeated, and nothing on the server would skip the finished step then.
        await Run(new Sequence { Variables = { outputs }, Activities = { once } }).Succeeds();
        var line = Assert.Single(_robot.Texts(TraceEventType.Error));
        Assert.Contains("could not record that. No answer. The output 'Login' has the type SecureString.", line);
        Assert.EndsWith("The step can run again if this job is repeated.", line);
    }

    [Fact]
    public async Task LostClaimCountsMoreThanARefusedOutput()
    {
        // A StepOutputException would say that the step is recorded, but another job has it now.
        var outputs = new Variable<Dictionary<string, object>>("outputs", _ => Values("Login", Secret("hidden")));
        var once = Once(Step(() =>
        {
            _clock.Sleep(31);
            Claimed(seconds: 600).GetAwaiter().GetResult();
        }));
        once.Outputs = new InOutArgument<Dictionary<string, object>>(outputs);
        await Run(new Sequence { Variables = { outputs }, Activities = { once } }).Fails<LeaseLostException>();
    }

    private sealed class Read<T> : CodeActivity
    {
        public InArgument<T> Value { get; set; } = null!;
        public Action<T> Then = null!;
        protected override void Execute(CodeActivityContext context) => Then(Value.Get(context));
    }
}
