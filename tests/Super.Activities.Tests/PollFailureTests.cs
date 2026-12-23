using System.Activities;
using System.Activities.Statements;
using Xunit;

namespace Super.Activities.Tests;

public sealed class PollFailureTests
{
    private const string Listed = "System.ArgumentException; System.IO.IOException";
    private readonly ManualTimers _timers = new();
    private int _checks;

    // Fails in one step of each check while the callback returns an exception. Checks start at 0, 2 and 4 seconds.
    private PollUntil<string> Scope(string step, Func<int, Exception?> fail)
    {
        TResult Read<TResult>(string name, TResult result) => name == step && fail(_checks) is { } failure ? throw failure : result;
        return new()
        {
            Body = new ActivityAction { Handler = new Step(() => { _checks++; Read("body", 0); }) },
            Value = new Read<string>(() => Read("value", $"value {_checks}")),
            Condition = new Read<bool>(() => Read("condition", false)),
            Timeout = TimeSpan.FromSeconds(5),
            Strategy = BackoffStrategy.Fixed,
            InitialDelay = TimeSpan.FromSeconds(2),
            NotReadyOn = Listed
        };
    }

    private Task<WorkflowApplicationCompletedEventArgs> Run(Activity workflow) => new Job(workflow, _timers).RunToEnd(_timers);

    [Theory]
    [InlineData("body", null)]
    [InlineData("value", null)]
    [InlineData("condition", "value 1")]
    public async Task ListedFailureCountsAsNotReadyYet(string step, string? afterFailure)
    {
        var scope = Scope(step, check => check == 1 ? new FileNotFoundException() : null);
        var result = new Variable<string>();
        var seen = new List<string?>();
        scope.Result = result;
        // Read the output at the start of each check to see what the failed one left behind.
        scope.Body!.Handler = new Sequence
        {
            Activities = { new Report { Text = new InArgument<string>(result), Store = seen.Add }, scope.Body.Handler }
        };
        scope.ThrowOnTimeout = false;
        await Run(new Sequence { Variables = { result }, Activities = { scope } });
        Assert.Equal(3, _checks);
        Assert.Equal([null, afterFailure, "value 2"], seen);
    }

    [Theory]
    [InlineData("body", null)]
    [InlineData("value", "")]
    [InlineData("condition", " ;\r\n, ")]
    [InlineData("body", "System.ArgumentException, System.IO.FileNotFoundException")]
    public async Task UnlistedFailurePropagatesAtOnce(string step, string? listed)
    {
        var failure = new IOException("offline");
        var scope = Scope(step, _ => failure);
        scope.NotReadyOn = listed!;
        scope.ThrowOnTimeout = false;
        var job = await Run(scope);

        Assert.Same(failure, job.TerminationException);
        Assert.Contains("Execute", failure.StackTrace);
        Assert.Equal(1, _checks);
        Assert.Empty(_timers.Waits);
    }

    public static TheoryData<Exception> NeverNotReady => new()
    {
        new UiPath.Core.BusinessRuleException(),
        new UiPath.Core.SpecialCase(),
        new InvalidOperationException("wrapped", new UiPath.Core.BusinessRuleException()),
        new OperationCanceledException(),
        new TaskCanceledException("HTTP timeout", new TimeoutException()),
        new Coordination.Activities.CircuitOpenException(),
        new AccessViolationException(),
        new StackOverflowException()
    };

    [Theory]
    [MemberData(nameof(NeverNotReady), DisableDiscoveryEnumeration = true)]
    public async Task BusinessCancellationAndFatalErrorsPropagateEvenIfListed(Exception failure)
    {
        var scope = Scope("body", _ => failure);
        scope.NotReadyOn = "System.Exception";
        scope.ThrowOnTimeout = false;
        Assert.Same(failure, (await Run(scope)).TerminationException);
        Assert.Equal(1, _checks);
    }

    [Theory]
    [InlineData(3, "No check returned a value.")]
    [InlineData(2, "Last value type: System.String.")]
    public async Task TimeoutCarriesTheMostRecentListedFailure(int failedChecks, string value)
    {
        var failures = new List<Exception>();
        var job = await Run(Scope("value", check =>
        {
            if (check > failedChecks) return null;
            failures.Add(new IOException($"locked {check}"));
            return failures[^1];
        }));

        var error = Assert.IsType<TimeoutException>(job.TerminationException);
        Assert.EndsWith("Attempts: 3. " + value, error.Message);
        Assert.Same(failures[failedChecks - 1], error.InnerException);
    }

    [Fact]
    public async Task FailedStepStopsItsSequenceAndSkipsTheValue()
    {
        int afterFailure = 0, values = 0;
        var scope = Scope("body", check => check < 3 ? new IOException() : null);
        scope.Body!.Handler = new Sequence { Activities = { scope.Body.Handler, new Step(() => afterFailure++) } };
        scope.Value = new Read<string>(() => $"value {++values}");
        scope.ThrowOnTimeout = false;
        var job = await Run(scope);
        Assert.Equal(3, job.Outputs["Attempts"]);
        Assert.Equal(1, afterFailure);
        Assert.Equal("value 1", job.Outputs["Result"]);
    }

    private sealed class Report : CodeActivity
    {
        public InArgument<string> Text { get; set; } = new();
        internal required Action<string?> Store { get; init; }
        protected override void Execute(CodeActivityContext context) => Store(Text.Get(context));
    }
}
