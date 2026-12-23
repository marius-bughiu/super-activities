using System.Activities;
using System.Diagnostics;
using Xunit;
using static Super.Coordination.Activities.Tests.Make;
using Activity = System.Activities.Activity;

namespace Super.Coordination.Activities.Tests;

/// <summary>Was Step Done, Mark Step Done and Clear Idempotency Key.</summary>
public sealed class StepActivityTests
{
    private readonly TestServer _server = new();
    private readonly Robot _robot = Robot.Create();

    private Job Start(Activity step) => new Job(step, _server, _robot.Runtime).Start();

    private static T Ready<T>(T step) where T : StepActivity
    {
        (step.Key, step.ConnectionString) = ("INV-1/post", Connected);
        return step;
    }

    private async Task<T> Get<T>(StepActivity step, string output) => (T)(await Start(Ready(step)).Succeeds())[output];

    private Task<bool> IsDone() => Get<bool>(new WasStepDone(), "IsDone");

    [Fact]
    public async Task MarkAndClearDecideWhetherAStepIsDone()
    {
        Assert.False(await IsDone());
        Assert.False(await Get<bool>(new ClearIdempotencyKey(), "WasCleared"));
        Assert.False(await Get<bool>(new MarkStepDone(), "AlreadyDone"));
        Assert.True(await IsDone());
        Assert.True(await Get<bool>(new MarkStepDone(), "AlreadyDone"));

        // Run Once uses the same record.
        var bodies = 0;
        Task Once() => new Job(Make.Ready(new RunOnce { Key = "INV-1/post", Body = Body(Step(() => bodies++)) }), _server).Start().Succeeds();
        await Once();
        Assert.Equal(0, bodies);
        Assert.True(await Get<bool>(new ClearIdempotencyKey(), "WasCleared"));
        Assert.False(await IsDone());
        await Once();
        Assert.Equal(1, bodies);
        Assert.True(await IsDone());
        Assert.Empty(_robot.Lines);
        Assert.True(_server.AllClosed);
    }

    [Fact]
    public async Task FirstMarkKeepsItsOutputs()
    {
        MarkStepDone Mark(string document) => new() { Outputs = new(_ => Values("Document", document)) };
        Assert.False(await Get<bool>(Mark("DOC-1"), "AlreadyDone"));
        Assert.True(await Get<bool>(Mark("DOC-2"), "AlreadyDone"));
        var values = new Variable<Dictionary<string, object>>();
        object? found = null;
        await Start(new System.Activities.Statements.Sequence
        {
            Variables = { values },
            Activities = { Ready(new WasStepDone { Outputs = values }), new Look { Value = values, Then = one => found = one["Document"] } }
        }).Succeeds();
        Assert.Equal("DOC-1", found);
    }

    [Fact]
    public async Task ClaimOfARunningJobIsNeitherDoneNorChanged()
    {
        var claim = new Claim(_server.Open(), ResourceKey.Create("step", "global:0::INV-1/post"), TimeSpan.FromMinutes(1));
        await claim.TryAsync(default);
        Assert.False(await IsDone());
        Assert.StartsWith("'Mark Step Done' cannot use step ", (await Start(Ready(new MarkStepDone())).Fails<StepInProgressException>()).Message);
        Assert.StartsWith("'Clear Idempotency Key' cannot use step ", (await Start(Ready(new ClearIdempotencyKey())).Fails<StepInProgressException>()).Message);
        Assert.True(await claim.RenewAsync(default));
    }

    [Fact]
    public async Task RefusedOutputStillMarksTheStep()
    {
        var mark = new MarkStepDone { Outputs = new(_ => Values("AccessToken", "hidden")) };
        var error = await Start(Ready(mark)).Fails<StepOutputException>();
        Assert.Contains("'AccessToken' has the name of a secret", error.Message);
        Assert.DoesNotContain("hidden", error.ToString());
        Assert.True(await IsDone());
    }

    [Fact]
    public async Task SensitiveNamesOfTheProjectApplyToBothActivities()
    {
        _robot.SensitiveNames = "iban";
        var mark = new MarkStepDone { Outputs = new(_ => Values("CustomerIban", "hidden")) };
        Assert.Contains("'CustomerIban' has the name of a secret", (await Start(Ready(mark)).Fails<StepOutputException>()).Message);
        var outputs = new Variable<Dictionary<string, object>>("outputs", _ => Values("CustomerIban", "hidden"));
        var once = Make.Ready(new RunOnce { Key = "INV-2/post", Body = Body(), Outputs = new InOutArgument<Dictionary<string, object>>(outputs) });
        await Start(new System.Activities.Statements.Sequence { Variables = { outputs }, Activities = { once } }).Fails<StepOutputException>();

        // Without the setting the same name is accepted.
        _robot.SensitiveNames = null;
        await Start(Ready(new ClearIdempotencyKey())).Succeeds();
        await Start(Ready(new MarkStepDone { Outputs = new(_ => Values("CustomerIban", "x")) })).Succeeds();
    }

    [Fact]
    public async Task RetentionIsCheckedBeforeTheRequest()
    {
        await Start(Ready(new MarkStepDone { Retention = TimeSpan.Zero })).Fails<ArgumentOutOfRangeException>();
        Assert.Empty(_server.Opened);
    }

    [Fact]
    public async Task UnreachableServerIsAnErrorAndNotAnUnfinishedStep()
    {
        _server.Connecting = _ => throw new CoordinationStoreException("Cannot connect.");
        await Start(Ready(new WasStepDone())).Fails<CoordinationStoreException>();
        Assert.True(_server.AllClosed);
    }

    [Theory]
    [InlineData("Provider")]
    [InlineData("ConnectionString")]
    [InlineData("Key")]
    public async Task RejectsInvalidInputsBeforeContactingTheServer(string input)
    {
        var step = Ready(new WasStepDone());
        if (input == "Provider") step.Provider = (CoordinationProvider)9;
        else if (input == "Key") step.Key = "";
        else step.ConnectionString = new(_ => null!);
        Assert.IsAssignableFrom<ArgumentException>((await Start(step).Completed).TerminationException);
        Assert.Empty(_server.Opened);
    }

    [Fact]
    public async Task CancelDoesNotWaitForAHangingDriver()
    {
        var answer = new TaskCompletionSource();
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.Asking = _ =>
        {
            asked.SetResult();
            return answer.Task;
        };
        var job = Start(Ready(new MarkStepDone()));
        await asked.Task.WaitAsync(Job.Limit);
        job.App.Cancel(Job.Limit);
        await job.IsCanceled();
        answer.SetResult();
        await ManualClock.Eventually(() => _server.AllClosed);
    }

    private sealed class Look : CodeActivity
    {
        public InArgument<Dictionary<string, object>> Value { get; set; } = null!;
        public Action<Dictionary<string, object>> Then = null!;
        protected override void Execute(CodeActivityContext context) => Then(Value.Get(context));
    }
}
