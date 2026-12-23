using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using Super.Extensions.Tests;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;
using Stopwatch = System.Diagnostics.Stopwatch;

[assembly: Super.Extensions.SuperExtension(typeof(SuperScopeTests.DenyWrites))]

namespace Super.Extensions.Tests;

public sealed class SuperScopeTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private sealed class Policy(string name, Func<SuperScopeContext, SuperScopeDecision> check) : ISuperScopeInterceptor
    {
        public string Name => name;
        public SuperScopeDecision BeforeSchedule(SuperScopeContext context) => check(context);
    }

    public sealed class DenyWrites : ISuperScopeInterceptor
    {
        public string Name => "deny-writes";
        public SuperScopeDecision BeforeSchedule(SuperScopeContext context) =>
            context.ChildType == typeof(WriteMessage) ? SuperScopeDecision.Deny : SuperScopeDecision.Allow;
    }

    private sealed class Step(Action<ActivityContext> run) : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) => run(context);
    }

    private sealed class MessageSource
    {
        public int Reads { get; private set; }
        public string Read() { Reads++; return "permitted write"; }
    }

    private sealed class Capture : CodeActivity
    {
        public InArgument<SuperPolicyViolationException> Error { get; set; } = new();
        internal SuperPolicyViolationException? Caught { get; private set; }
        protected override void Execute(CodeActivityContext context) => Caught = Error.Get(context);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryCatchSeesTheDenialBeforeWriteMessageCanEvenReadItsInput(bool deny)
    {
        var source = new MessageSource();
        var write = new WriteMessage { Message = new InArgument<string>(_ => source.Read()) };
        var argument = new DelegateInArgument<SuperPolicyViolationException>();
        var handler = new Capture { Error = new(argument) };
        var before = 0;
        var after = 0;
        var root = new TryCatch
        {
            Try = new SuperScope { Activities = { new Step(_ => before++), write, new Step(_ => after++) } },
            Catches =
            {
                new Catch<SuperPolicyViolationException>
                {
                    Action = new ActivityAction<SuperPolicyViolationException> { Argument = argument, Handler = handler }
                }
            }
        };
        new WorkflowInvoker(root).UseSuperExtensions(root, deny ? [new DenyWrites()] : []).Invoke(Timeout);

        Assert.Equal(1, before);
        Assert.Equal(deny ? 0 : 1, source.Reads);
        Assert.Equal(deny ? 0 : 1, after);
        if (deny) Assert.Equal(write.Id, Assert.IsType<SuperPolicyViolationException>(handler.Caught).ChildId);
        else Assert.Null(handler.Caught);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void DiscoveryTakesEffectFromTheNextDirectChild(bool firstInEntry, bool fallback)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "project.json"),
                """{"dependencies":{"Super.Extensions.Tests":"[1.0.0]"}}""");
            var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
            var robot = (RecordingExecutorRuntime)runtime;
            robot.JobInformation = FakeJobInformation.Create(directory.FullName);
            robot.Settings = new DictionarySettingsReader(new()
            {
                [SuperExtensionsSettingKeys.AllowedExtensionTypes] = typeof(DenyWrites).FullName!
            });
            var scope = new SuperScope { Activities = { new WriteMessage { Message = "unexpected" } } };
            var root = new Sequence { Activities = { scope } };
            if (firstInEntry) root.Activities.Insert(0, new SuperInitialize());
            else scope.Activities.Insert(0, new SuperInitialize());
            if (fallback) root.Activities.Insert(0,
                new Step(c => c.GetExtension<ExtensionDispatchTrackingParticipant>().Stop()));
            var invoker = new WorkflowInvoker(root);
            invoker.Extensions.Add(runtime);
            Assert.Throws<SuperPolicyViolationException>(() => invoker.Invoke(Timeout));
            Assert.Contains(robot.Messages, m => m.Contains(fallback ? "path=Reflection" : "path=Provider"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithoutPoliciesScopesAreSilentAndRestoreTheCaller(bool registeredHost)
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var steps = new List<SuperScopeInfo?>();
        Step Read() => new(c => steps.Add(SuperExtensions.ScopeForRun(c)));
        var root = new Sequence
        {
            Activities =
            {
                Read(), new SuperScope(), new SuperScope
                {
                    Activities = { Read(), new SuperScope { Activities = { Read() } }, Read() }
                }, Read()
            }
        };
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(runtime);
        if (registeredHost) invoker.UseSuperExtensions(root, []);
        invoker.Invoke(Timeout);
        Assert.Empty(((RecordingExecutorRuntime)runtime).Messages);
        Assert.Equal(5, steps.Count);
        Assert.Null(steps[0]);
        Assert.NotNull(steps[1]);
        Assert.Same(steps[1], steps[2]!.Parent);
        Assert.Same(steps[1], steps[3]);
        Assert.Null(steps[4]);
    }

    [Fact]
    public void NestedScopesWrapEachDirectChildInOrderAndLeaveGrandchildrenToTheirParent()
    {
        var calls = new List<string>();
        var inputs = new List<SuperScopeContext>();
        Guid workflow = default;
        SuperScopeInfo? inner = null;
        Policy Wrap(string name) => new(name, child =>
        {
            calls.Add($"{name}+{child.DisplayName}");
            inputs.Add(child);
            return SuperScopeDecision.Wrap(result =>
            {
                calls.Add($"{name}-{child.DisplayName}.{result.Outcome}");
                return SuperScopeAction.Continue;
            });
        });
        var root = new SuperScope
        {
            Activities =
            {
                new SuperScope
                {
                    DisplayName = "nested",
                    Activities =
                    {
                        new Sequence
                        {
                            DisplayName = "container",
                            Activities =
                            {
                                new Step(c =>
                                {
                                    calls.Add("body");
                                    inner = SuperExtensions.ScopeForRun(c);
                                    workflow = c.WorkflowInstanceId;
                                })
                            }
                        }
                    }
                }
            }
        };

        new WorkflowInvoker(root).UseSuperExtensions(root, [Wrap("A"), Wrap("B")]).Invoke(Timeout);
        Assert.Equal(["A+nested", "B+nested", "A+container", "B+container", "body",
            "B-container.Closed", "A-container.Closed", "B-nested.Closed", "A-nested.Closed"], calls);
        Assert.Same(inner!.Parent, inputs[0].Scope);
        Assert.Same(inner, inputs[2].Scope);
        Assert.All(inputs, input => Assert.Equal(workflow, input.Run.WorkflowInstanceId));
    }

    [Theory]
    [InlineData("resume", SuperScopeOutcome.Closed)]
    [InlineData("cancel", SuperScopeOutcome.Canceled)]
    [InlineData("abort", SuperScopeOutcome.Aborted)]
    public async Task TimingIncludesTheEntireIdleIntervalAndUnwindsOnce(string end, SuperScopeOutcome expected)
    {
        var results = new List<SuperScopeResult>();
        var later = 0;
        var root = new SuperScope { Activities = { new WaitForSignal(), new Step(_ => later++) } };
        var policy = new Policy("time", c => c.ChildType == typeof(WaitForSignal)
            ? SuperScopeDecision.Wrap(r => { results.Add(r); return SuperScopeAction.Retry; })
            : SuperScopeDecision.Allow);
        var app = new WorkflowApplication(root).UseSuperExtensions(root, [policy]);
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Idle = _ => idle.TrySetResult();
        app.Aborted = _ => done.TrySetResult("Aborted");
        app.Completed = e => done.TrySetResult(e.CompletionState.ToString());
        app.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        Assert.Empty(results);
        var watch = Stopwatch.StartNew();
        await Task.Delay(40);
        watch.Stop();
        if (end == "abort") app.Abort("stop");
        else if (end == "cancel") app.Cancel(Timeout);
        else Assert.Equal(BookmarkResumptionResult.Success, app.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout));

        Assert.Equal(expected.ToString(), await done.Task.WaitAsync(Timeout));
        var result = Assert.Single(results);
        Assert.Equal(expected, result.Outcome);
        Assert.Null(result.FaultType);
        Assert.True(result.Duration >= watch.Elapsed, $"{result.Duration} < {watch.Elapsed}");
        Assert.Equal(end == "resume" ? 1 : 0, later);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFaultDuringCancellationPreservesTheWorkflowAbort(bool wrap)
    {
        var cleanup = new IOException("cleanup");
        var root = new SuperScope
        {
            Activities =
            {
                new CancellationScope
                {
                    Body = new WaitForSignal(),
                    CancellationHandler = new Step(_ => throw cleanup)
                }
            }
        };
        var results = new List<SuperScopeResult>();
        var checks = 0;
        var policy = new Policy("cancel", _ =>
        {
            checks++;
            return wrap ? SuperScopeDecision.Wrap(r => { results.Add(r); return SuperScopeAction.Retry; })
                : SuperScopeDecision.Allow;
        });
        var app = new WorkflowApplication(root).UseSuperExtensions(root, [policy]);
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Idle = _ => idle.TrySetResult();
        app.Aborted = e => done.TrySetResult(e.Reason);
        app.Completed = e => done.TrySetResult(e.TerminationException);
        app.Run(Timeout);
        await idle.Task.WaitAsync(Timeout);
        app.Cancel(Timeout);
        var failure = await done.Task.WaitAsync(Timeout);
        Assert.Same(cleanup, failure?.GetBaseException());
        Assert.Equal(1, checks);
        if (wrap) Assert.Equal(SuperScopeOutcome.Aborted, Assert.Single(results).Outcome);
        else Assert.Empty(results);
    }

    [Theory]
    [InlineData("deny")]
    [InlineData("throw")]
    [InlineData("null")]
    public void FailedCheckDoesNotLeakInputOrRunFurtherChecks(string mode)
    {
        var calls = new List<string>();
        var wrapper = new Policy("outer", c =>
        {
            calls.Add(c.DisplayName);
            return SuperScopeDecision.Wrap(r =>
            {
                calls.Add($"{r.Outcome}.{r.Duration.Ticks}");
                return SuperScopeAction.Retry;
            });
        });
        var block = new Policy("block", _ => mode switch
        {
            "deny" => SuperScopeDecision.Deny,
            "throw" => throw new InvalidOperationException("private details"),
            _ => null!
        });
        var last = new Policy("last", _ => { calls.Add("late"); return SuperScopeDecision.Allow; });
        var target = new Step(_ => calls.Add("ran")) { DisplayName = "Send fake-credential@example.org" };
        var root = new SuperScope { Activities = { target } };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [wrapper, block, last]);
        var denial = Assert.Throws<SuperPolicyViolationException>(() => invoker.Invoke(Timeout));
        Assert.Null(denial.InnerException);
        Assert.DoesNotContain("private details", denial.ToString());
        Assert.DoesNotContain("fake-credential", denial.ToString());
        Assert.Equal(2, calls.Count);
        Assert.Equal("Send [redacted]", calls[0]);
        Assert.Equal("Denied.0", calls[1]);
    }

    [Theory]
    [InlineData("retry", 3)]
    [InlineData("continue", 1)]
    [InlineData("throw", 1)]
    [InlineData("invalid", 1)]
    [InlineData("cancel", 1)]
    public void WrappersSeeTheFaultBeforePropagationAndCannotMaskIt(string response, int expected)
    {
        Exception error = response == "cancel" ? new OperationCanceledException() : new IOException("private input");
        var calls = new List<SuperScopeResult>();
        var starts = new List<int>();
        var attempts = 0;
        var root = new SuperScope { Activities = { new Step(_ => { attempts++; throw error; }) } };
        var outer = new Policy("outer", c =>
        {
            starts.Add(c.Attempt);
            return SuperScopeDecision.Wrap(result =>
            {
                calls.Add(result);
                return response == "continue" ? SuperScopeAction.Continue : SuperScopeAction.Retry;
            });
        });
        var inner = new Policy("inner", _ => SuperScopeDecision.Wrap(_ => response switch
        {
            "throw" => throw new ArgumentException("bad callback"),
            "invalid" => (SuperScopeAction)123,
            _ => SuperScopeAction.Continue
        }));
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [outer, inner]);
        var failure = Record.Exception(() => invoker.Invoke(Timeout));
        Assert.Same(error, failure);
        Assert.Equal(expected, attempts);
        Assert.Equal(Enumerable.Range(1, expected), starts);
        Assert.Equal(expected, calls.Count);
        Assert.All(calls, r =>
        {
            Assert.Equal(error.GetType(), r.FaultType);
            Assert.Equal(SuperScopeOutcome.Faulted, r.Outcome);
        });
    }

    [Fact]
    public void RetryWaitsForFaultedContainerToStopAndRechecksAllPolicies()
    {
        var starts = new List<int>();
        var outcomes = new List<SuperScopeOutcome>();
        var runs = 0;
        var alwaysLast = 0;
        var root = new SuperScope
        {
            Activities =
            {
                new Sequence
                {
                    Activities =
                    {
                        new Step(_ => { if (++runs == 1) throw new IOException(); }),
                        new Step(_ => alwaysLast++)
                    }
                },
                new Step(_ => alwaysLast++)
            }
        };
        var policy = new Policy("retry", c =>
        {
            starts.Add(c.Attempt);
            return SuperScopeDecision.Wrap(result =>
            {
                outcomes.Add(result.Outcome);
                return SuperScopeAction.Retry;
            });
        });
        new WorkflowInvoker(root).UseSuperExtensions(root, [policy]).Invoke(Timeout);
        Assert.Equal([1, 2, 1], starts);
        Assert.Equal([SuperScopeOutcome.Faulted, SuperScopeOutcome.Closed, SuperScopeOutcome.Closed], outcomes);
        Assert.Equal(2, runs);
        Assert.Equal(2, alwaysLast);
    }

    [Fact]
    public void NestedDenialNeverRetriesTheEnclosingScope()
    {
        var attempts = 0;
        var root = new SuperScope { Activities = { new SuperScope { Activities = { new WriteMessage() } } } };
        var retry = new Policy("retry", c =>
        {
            if (c.ChildType == typeof(SuperScope)) attempts++;
            return SuperScopeDecision.Wrap(_ => SuperScopeAction.Retry);
        });
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [retry, new DenyWrites()]);
        Assert.Throws<SuperPolicyViolationException>(() => invoker.Invoke(Timeout));
        Assert.Equal(1, attempts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OperationsSwitchesRemovePolicyBeforeTheFirstCheck(bool global)
    {
        int checks = 0, ran = 0;
        var root = new SuperScope { Activities = { new Step(_ => ran++) } };
        var policy = new Policy("absent", _ => { checks++; return SuperScopeDecision.Deny; });
        var key = global ? "SUPER_DISABLED" : "SUPER_DISABLED_EXTENSIONS";
        var previous = Environment.GetEnvironmentVariable(key);
        try
        {
            Environment.SetEnvironmentVariable(key, global ? "true" : typeof(Policy).FullName);
            new WorkflowInvoker(root).UseSuperExtensions(root, [policy]).Invoke(Timeout);
        }
        finally { Environment.SetEnvironmentVariable(key, previous); }
        Assert.Equal(1, ran);
        Assert.Equal(0, checks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnInstalledPolicyCannotBeBypassedByAListenerFailure(bool suspended)
    {
        int checks = 0, ran = 0;
        var policy = new Policy("installed", _ => { checks++; return SuperScopeDecision.Allow; });
        var root = new Sequence
        {
            Activities =
            {
                new Step(c =>
                {
                    var dispatcher = c.GetExtension<ExtensionDispatchTrackingParticipant>();
                    if (suspended) dispatcher.Suspend();
                    else
                    {
                        dispatcher.Failures.Threshold = 1;
                        dispatcher.Failures.RecordFailure(policy, "AppliesTo", null, new Exception());
                    }
                }),
                new SuperScope { Activities = { new Step(_ => ran++) } }
            }
        };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [policy]);
        Assert.Throws<SuperPolicyViolationException>(() => invoker.Invoke(Timeout));
        Assert.Equal(0, ran);
        Assert.Equal(0, checks);
    }

    [Theory]
    [InlineData("before", 0)]
    [InlineData("after", 2)]
    [InlineData("invalid", 2)]
    [InlineData("deny", 0)]
    public void CallbackFailuresCountAndTripTheBreakerWithoutDisclosingDetails(string mode, int expectedBodies)
    {
        int checks = 0, bodies = 0;
        var runtime = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        var robot = (RecordingExecutorRuntime)runtime;
        robot.Settings = new DictionarySettingsReader(new() { [SuperExtensionsSettingKeys.FailureThreshold] = "2" });
        var policy = new Policy("count", _ =>
        {
            checks++;
            if (mode == "before") throw new IOException("private details");
            if (mode == "deny") return SuperScopeDecision.Deny;
            return SuperScopeDecision.Wrap(_ => mode == "invalid" ? (SuperScopeAction)12
                : throw new IOException("private details"));
        });
        var root = new Sequence { Activities = { new SuperInitialize() } };
        for (int i = 0; i < 3; i++)
        {
            root.Activities.Add(new TryCatch
            {
                Try = new SuperScope { Activities = { new Step(_ => bodies++) } },
                Catches =
                {
                    new Catch<SuperPolicyViolationException>
                    {
                        Action = new ActivityAction<SuperPolicyViolationException> { Handler = new Sequence() }
                    }
                }
            });
        }
        SuperStatus? status = null;
        root.Activities.Add(new Step(c => status = SuperExtensions.StatusForRun(c)));
        var host = new WorkflowInvoker(root).UseSuperExtensions(root, [policy]);
        host.Extensions.Add(runtime);
        host.Invoke(Timeout);
        var denied = mode == "deny";
        Assert.Equal(expectedBodies, bodies);
        Assert.Equal(denied ? 3 : 2, checks);
        Assert.Equal(denied ? 0 : 2, status!.ExtensionErrors);
        Assert.Equal(!denied, status.DisabledExtensions.Contains(typeof(Policy).FullName!));
        Assert.DoesNotContain(robot.Messages, m => m.Contains("private details"));
        Assert.Equal(denied ? 0 : 2, robot.Messages.Count(m => m.Contains("SUPER-D005")));
    }

    [Fact]
    public void NullStepsAndNullWrappersAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => SuperScopeDecision.Wrap(null!));
        Assert.Throws<ArgumentNullException>(() => SuperExtensions.ScopeForRun(null!));
        var root = new SuperScope { Activities = { null! } };
        Assert.Throws<InvalidWorkflowException>(() => WorkflowInvoker.Invoke(root, Timeout));
    }
}
