using System.Activities;
using System.Activities.Expressions;
using System.Activities.Statements;
using System.Activities.Validation;
using Xunit;

namespace Super.Activities.Tests;

public sealed class RetryTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(8);
    private sealed class Step(Action action) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => action();
    }

    private sealed class Check(Func<bool> evaluate) : CodeActivity<bool>
    {
        protected override bool Execute(CodeActivityContext context) => evaluate();
    }

    private static ActivityAction ActionFor(Action action) => new() { Handler = new Step(action) };

    private static RetryWithBackoff Scope(Action action) => new() { Body = ActionFor(action), InitialDelay = TimeSpan.Zero };

    [Fact]
    public void RetryThenSucceedReportsBothAttemptsAndMostRecentFailure()
    {
        var error = new IOException("transient");
        var calls = 0;
        var scope = Scope(() => { if (++calls == 1) throw error; });
        var outputs = WorkflowInvoker.Invoke(scope, Limit);
        Assert.Equal(2, calls);
        Assert.Equal(2, outputs["Attempts"]);
        Assert.Same(error, outputs["LastException"]);
    }

    [Fact]
    public void SucceedsImmediatelyWithoutCleanupAndCancelsDeadline()
    {
        var calls = 0;
        var scope = Scope(() => calls++);
        scope.Deadline = TimeSpan.FromMinutes(1);
        scope.BeforeRetry = ActionFor(() => throw new InvalidOperationException());
        var result = WorkflowInvoker.Invoke(scope, Limit);
        Assert.Equal(1, calls);
        Assert.Equal(1, result["Attempts"]);
        Assert.Null(result["LastException"]);
    }

    [Fact]
    public void ChecksConditionOnlyAfterSuccessfulBodyAndCleansUpBeforeEachRetry()
    {
        var order = new List<string>();
        var scope = Scope(() =>
        {
            order.Add("body");
            if (order.Count == 1) throw new IOException();
        });
        scope.BeforeRetry = ActionFor(() => order.Add("reset"));
        var checks = 0;
        scope.Condition = new Check(() => { order.Add("check"); return ++checks == 2; });
        var result = WorkflowInvoker.Invoke(scope, Limit);
        Assert.Equal(3, result["Attempts"]);
        Assert.IsType<IOException>(result["LastException"]);
        Assert.Equal(["body", "reset", "body", "check", "reset", "body", "check"], order);
    }

    [Fact]
    public void RetryableConditionFaultUsesTheSameBudget()
    {
        var calls = 0;
        var scope = Scope(() => calls++);
        scope.Condition = new Check(() => calls == 1 ? throw new IOException() : true);
        var result = WorkflowInvoker.Invoke(scope, Limit);
        Assert.Equal(2, result["Attempts"]);
        Assert.IsType<IOException>(result["LastException"]);
    }

    [Fact]
    public void HandledErrorsStayInsideTheBody()
    {
        var catches = 0;
        var scope = new RetryWithBackoff
        {
            Body = new ActivityAction
            {
                Handler = new TryCatch
                {
                    Try = new Step(() => throw new IOException()),
                    Catches =
                    {
                        new Catch<IOException>
                        {
                            Action = new ActivityAction<IOException> { Handler = new Step(() => catches++) }
                        }
                    }
                }
            }
        };
        var result = WorkflowInvoker.Invoke(scope, Limit);
        Assert.Equal(1, catches);
        Assert.Equal(1, result["Attempts"]);
        Assert.Null(result["LastException"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ChildFailureStopsItsSequenceAndSkipsTheCondition(bool withCondition)
    {
        int attempts = 0, afterFailure = 0, checks = 0;
        var scope = new RetryWithBackoff { InitialDelay = TimeSpan.Zero };
        scope.Body = new ActivityAction
        {
            Handler = new Sequence
            {
                Activities =
                {
                    new Step(() => { if (++attempts < 3) throw new IOException(); }),
                    new Step(() => afterFailure++)
                }
            }
        };
        if (withCondition) scope.Condition = new Check(() => { checks++; return true; });
        var result = WorkflowInvoker.Invoke(scope, Limit);
        Assert.Equal(3, attempts);
        Assert.Equal(3, result["Attempts"]);
        Assert.Equal(1, afterFailure);
        Assert.Equal(withCondition ? 1 : 0, checks);
    }

    [Fact]
    public void FailureAfterAllAttemptsPreservesTheOriginalStackInTryCatch()
    {
        var attempts = 0;
        var failures = new List<IOException>();
        var scope = Scope(() =>
        {
            var failure = new IOException($"attempt {++attempts}");
            failures.Add(failure);
            throw failure;
        });
        var actual = CatchFailure(scope);
        Assert.Equal(3, attempts);
        Assert.Same(failures[2], actual);
        Assert.Contains("Step.Execute", actual.StackTrace);
    }

    private static IOException CatchFailure(RetryWithBackoff scope)
    {
        var caught = new DelegateInArgument<IOException>();
        IOException? actual = null;
        var action = new TryCatch
        {
            Try = scope,
            Catches =
            {
                new Catch<IOException>
                {
                    Action = new ActivityAction<IOException>
                    {
                        Argument = caught,
                        Handler = new Capture { Error = new InArgument<IOException>(caught), Store = e => actual = e }
                    }
                }
            }
        };
        WorkflowInvoker.Invoke(action, Limit);
        return Assert.IsType<IOException>(actual);
    }

    private sealed class Capture : CodeActivity
    {
        public InArgument<IOException> Error { get; set; } = new();
        internal required Action<IOException> Store { get; init; }
        protected override void Execute(CodeActivityContext context) => Store(Error.Get(context));
    }

    [Fact]
    public void ConditionExhaustionAndCleanupErrorsCannotStartAnotherBody()
    {
        var attempts = 0;
        var scope = Scope(() => attempts++);
        scope.Condition = new Literal<bool>(false);
        var timeout = Assert.Throws<TimeoutException>(() => WorkflowInvoker.Invoke(scope, Limit));
        Assert.Contains("condition", timeout.Message);
        Assert.Equal(3, attempts);

        attempts = 0;
        var cleanup = new FormatException("cleanup");
        scope = Scope(() => attempts++);
        scope.Condition = new Literal<bool>(false);
        scope.BeforeRetry = ActionFor(() => throw cleanup);
        Assert.Same(cleanup, Assert.Throws<FormatException>(() => WorkflowInvoker.Invoke(scope, Limit)));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void ContinueOnErrorReturnsLastFailure()
    {
        var calls = 0;
        var scope = Scope(() => throw new IOException((++calls).ToString()));
        scope.ContinueOnError = true;
        scope.MaxAttempts = 2;
        var result = WorkflowInvoker.Invoke(scope, Limit);
        Assert.Equal(2, result["Attempts"]);
        Assert.Equal("2", Assert.IsType<IOException>(result["LastException"]).Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NeverRetryExcludesSubclassesAndTakesPriority(bool suppress)
    {
        var attempts = 0;
        var failure = new FileNotFoundException();
        var scope = Scope(() => { attempts++; throw failure; });
        scope.ContinueOnError = suppress;
        scope.RetryOn = "System.IO.FileNotFoundException";
        scope.NeverRetryOn = "System.ArgumentException; System.IO.IOException";
        if (suppress) Assert.Same(failure, WorkflowInvoker.Invoke(scope, Limit)["LastException"]);
        else Assert.Same(failure, Assert.Throws<FileNotFoundException>(() => WorkflowInvoker.Invoke(scope, Limit)));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void DeclinesAnOverBudgetRetryBeforeRunningCleanup()
    {
        var attempts = 0;
        var error = new IOException("last");
        var scope = Scope(() => { attempts++; throw error; });
        scope.BeforeRetry = ActionFor(() => throw new InvalidOperationException("unexpected cleanup"));
        scope.Deadline = TimeSpan.FromSeconds(5);
        scope.InitialDelay = TimeSpan.FromSeconds(6);
        Assert.Same(error, CatchFailure(scope));
        Assert.Equal(1, attempts);
        Assert.Contains("Step.Execute", error.StackTrace);
    }

    [Fact]
    public void DeadlineCancelsAnIdleBody()
    {
        var scope = new RetryWithBackoff
        {
            Body = new ActivityAction { Handler = new Delay { Duration = TimeSpan.FromMinutes(1) } },
            Deadline = TimeSpan.FromMilliseconds(50)
        };
        var error = Assert.Throws<TimeoutException>(() => WorkflowInvoker.Invoke(scope, Limit));
        Assert.Contains("deadline", error.Message);
    }

    [Fact]
    public void RequiresANonemptyBody()
    {
        foreach (var body in new ActivityAction?[] { null, new() })
        {
            var validation = ActivityValidationServices.Validate(new RetryWithBackoff { Body = body });
            Assert.Contains(validation.Errors, e => e.Message.Contains("requires a Body"));
        }
    }

    [Theory]
    [InlineData("MaxAttempts")]
    [InlineData("Deadline")]
    [InlineData("InitialDelay")]
    [InlineData("MaxDelay")]
    [InlineData("Strategy")]
    [InlineData("Jitter")]
    public void InvalidConfigurationFailsBeforeRunningTheBody(string argument)
    {
        var scope = Scope(() => throw new InvalidOperationException("unexpected attempt"));
        scope.ContinueOnError = true;
        switch (argument)
        {
            case "MaxAttempts": scope.MaxAttempts = 0; break;
            case "Deadline": scope.Deadline = TimeSpan.FromTicks(-1); break;
            case "InitialDelay": scope.InitialDelay = TimeSpan.FromTicks(-1); break;
            case "MaxDelay": scope.InitialDelay = TimeSpan.FromMinutes(1); break;
            case "Strategy": scope.Strategy = (BackoffStrategy)999; break;
            case "Jitter": scope.Strategy = BackoffStrategy.DecorrelatedJitter; break;
        }
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => WorkflowInvoker.Invoke(scope, Limit));
        Assert.Equal(argument == "Jitter" ? "InitialDelay" : argument, error.ParamName);
    }

    [Fact]
    public void BodyVariablesResetAndOuterVariablesSurviveAcrossAttempts()
    {
        var local = new Variable<int>("Local", 0);
        var outer = new Variable<int>("Outer", 0);
        var last = new Variable<Exception?>("Last", _ => new IOException("stale"));
        var scope = new RetryWithBackoff
        {
            InitialDelay = TimeSpan.Zero,
            LastException = last,
            Body = new ActivityAction
            {
                Handler = new Sequence
                {
                    Variables = { local },
                    Activities =
                    {
                        new Assign<int> { To = local, Value = new InArgument<int>(c => local.Get(c) + 1) },
                        new Assign<int> { To = outer, Value = new InArgument<int>(c => outer.Get(c) + local.Get(c)) }
                    }
                }
            },
            Condition = new LambdaValue<bool>(c => outer.Get(c) == 3)
        };
        var workflow = new Sequence
        {
            Variables = { outer, last },
            Activities =
            {
                scope,
                new If
                {
                    Condition = new InArgument<bool>(c => last.Get(c) != null || outer.Get(c) != 3),
                    Then = new Step(() => throw new Exception("Stale output or wrong count"))
                }
            }
        };
        WorkflowInvoker.Invoke(workflow, Limit);
    }

    [Fact]
    public async Task CachedDefinitionKeepsConcurrentAttemptsAndFailuresSeparate()
    {
        var scope = Scope(() => throw new IOException());
        scope.ContinueOnError = true;
        scope.InitialDelay = TimeSpan.FromMilliseconds(1);
        // Keep timer continuations runnable even on a two-core host. Blocking a
        // pool thread per workflow can starve the same pool that resumes the waits.
        Task<IDictionary<string, object>> InvokeAsync()
        {
            var invoker = new WorkflowInvoker(scope);
            return Task.Factory.FromAsync(invoker.BeginInvoke, invoker.EndInvoke, Limit, null);
        }
        await InvokeAsync();
        var runs = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => InvokeAsync()));
        Assert.All(runs, run => Assert.Equal(3, run["Attempts"]));
        Assert.Distinct(runs.Select(run => Assert.IsType<IOException>(run["LastException"])));
    }
}
