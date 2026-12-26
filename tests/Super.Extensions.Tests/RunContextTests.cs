using System.Activities;
using System.Activities.Statements;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using Xunit;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions.Tests;

public sealed class RunContextTests
{
    [Fact]
    public async Task OverlappingRobotJobsKeepTheirOwnContextThroughRepeatedInitialization()
    {
        using var attached = new Barrier(2);
        var jobs = Enumerable.Range(1, 2).Select(index =>
        {
            var job = JobRuntime.Create(ExecutorFeatureKeys.RunningJobInformation);
            job.ProcessName = $"Orders {index}";
            return Task.Factory.StartNew(() =>
            {
                var before = new ReadContext();
                var first = new ReadContext();
                var second = new ReadContext();
                var root = new Sequence
                {
                    Activities =
                    {
                        before, new SuperInitialize(), first,
                        new WaitForAll { Barrier = attached }, new SuperInitialize(), second,
                    }
                };
                var invoker = new WorkflowInvoker(root);
                invoker.Extensions.Add(job.Executor);
                invoker.Invoke(TimeSpan.FromSeconds(20));

                Assert.Null(before.Run);
                var run = Assert.IsType<RunContext>(first.Run);
                Assert.Same(run, second.Run);
                Assert.Equal(first.InstanceId, run.WorkflowInstanceId);
                Assert.Equal(job.JobId, run.JobId);
                Assert.Equal(job.ProcessName, run.ProcessName);
                Assert.Equal(job.JobId.ToString("N"), run.TraceId);
                return run;
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }).ToArray();

        var runs = await Task.WhenAll(jobs).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.NotSame(runs[0], runs[1]);
        Assert.NotEqual(runs[0].WorkflowInstanceId, runs[1].WorkflowInstanceId);
        Assert.NotEqual(runs[0].TraceId, runs[1].TraceId);
    }

    [Fact]
    public void RobotJobIdentityReachesBothCallbacksAndActivitiesOnAHostDispatcher()
    {
        var job = JobRuntime.Create(ExecutorFeatureKeys.RunningJobInformation);
        job.JobId = Guid.Parse("813bc423-dc95-4196-9094-f0dca4d57a4e");
        job.ProcessName = "Order intake";
        var probe = new ReadContext();
        var observer = new Observer();
        var root = new Sequence { Activities = { new SuperInitialize(), probe } };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer]);
        invoker.Extensions.Add(job.Executor);

        var first = Invoke(invoker, probe, observer);
        var second = Invoke(invoker, probe, observer);

        Assert.Equal(job.JobId, first.JobId);
        Assert.Equal(job.ProcessName, first.ProcessName);
        Assert.NotEqual(first.WorkflowInstanceId, second.WorkflowInstanceId);
        Assert.NotSame(first, second);
        Assert.Equal("813bc423dc9541969094f0dca4d57a4e", first.TraceId);
        Assert.Equal(first.TraceId, second.TraceId);
    }

    [Theory]
    [InlineData("Test tenant", "Test tenant")]
    [InlineData("   ", null)]
    public void FirstExplicitLabelsReachCallbacksWithoutBecomingCapturedArguments(string tenant, string? expected)
    {
        var first = new ReadContext();
        var second = new ReadContext();
        var root = new Sequence
        {
            Activities =
            {
                new SuperInitialize
                {
                    RobotName = "Order robot", FolderName = "Purchasing",
                    TenantName = tenant, OrganizationId = "Test organization",
                },
                first,
                new SuperInitialize
                {
                    RobotName = "Other robot", FolderName = "Other folder",
                    TenantName = "Other tenant", OrganizationId = "Other organization",
                },
                second,
                new WriteLine { Text = "ordinary input" },
            }
        };
        var observer = new Observer(a => a is ReadContext or SuperInitialize or WriteLine);
        new WorkflowInvoker(root).UseSuperExtensions(root, [observer], captureArguments: true)
            .Invoke(TimeSpan.FromSeconds(10));

        var run = Assert.IsType<RunContext>(first.Run);
        Assert.Same(run, second.Run);
        Assert.Equal("Order robot", run.RobotName);
        Assert.Equal("Purchasing", run.FolderName);
        Assert.Equal(expected, run.TenantName);
        Assert.Equal("Test organization", run.OrganizationId);
        var probes = observer.Calls.Where(c => c.Activity.Id == first.Id || c.Activity.Id == second.Id).ToArray();
        Assert.Equal(4, probes.Length);
        Assert.All(probes, c => Assert.Same(run, c.Run));
        var initializations = observer.Calls.Where(c => c.Activity.TypeName == typeof(SuperInitialize).FullName).ToArray();
        Assert.Equal(4, initializations.Length);
        Assert.All(initializations, c => Assert.Empty(c.Arguments));
        Assert.Contains(observer.Calls, c => c.Arguments.TryGetValue("Text", out var value) && value is "ordinary input");
    }

    [Theory]
    [InlineData("abcdefab-4642-4355-3000-2975abcdefab", "abcdefab-4642-4355-3000-2975abcdefab")]
    [InlineData("4111 1111 1111 1111", "411111******1111")]
    public void AnOrganizationIdKeepsDigitsThatLookLikeACardNumber(string id, string expected)
    {
        var probe = new ReadContext();
        var root = new Sequence { Activities = { new SuperInitialize { OrganizationId = id }, probe } };
        new WorkflowInvoker(root).UseSuperExtensions(root, []).Invoke(TimeSpan.FromSeconds(10));
        Assert.Equal(expected, probe.Run?.OrganizationId);
    }

    [Fact]
    public void BindingProcessMetadataWithoutAJobIdKeepsTheHostTraceAndLeavesTheEarlierSnapshotAlone()
    {
        var job = JobRuntime.Create(ExecutorFeatureKeys.RunningJobInformation);
        job.JobId = Guid.Empty;
        var before = new ReadContext();
        var after = new ReadContext();
        var root = new Sequence { Activities = { before, new SuperInitialize(), after } };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, []);
        invoker.Extensions.Add(job.Executor);
        invoker.Invoke(TimeSpan.FromSeconds(10));

        var initial = Assert.IsType<RunContext>(before.Run);
        var bound = Assert.IsType<RunContext>(after.Run);
        Assert.Null(initial.ProcessName);
        Assert.Equal(job.ProcessName, bound.ProcessName);
        Assert.Null(bound.JobId);
        Assert.Equal(initial.WorkflowInstanceId, bound.WorkflowInstanceId);
        Assert.Equal(initial.TraceId, bound.TraceId);
    }

    [Fact]
    public void UnsupportedJobInformationLeavesTheAttachedContextAnonymous()
    {
        var probe = new ReadContext();
        var root = new Sequence { Activities = { new SuperInitialize(), probe } };
        RunContext Run(JobRuntime job)
        {
            var invoker = new WorkflowInvoker(root);
            invoker.Extensions.Add(job.Executor);
            invoker.Invoke(TimeSpan.FromSeconds(10));
            return Assert.IsType<RunContext>(probe.Run);
        }

        // A later job using the same workflow must not inherit the previous Robot's identity.
        var previous = JobRuntime.Create(ExecutorFeatureKeys.RunningJobInformation);
        var prior = Run(previous);
        Assert.Equal(previous.JobId, prior.JobId);
        var hidden = JobRuntime.Create();
        hidden.ProcessName = "Hidden";
        var run = Run(hidden);
        Assert.Null(run.JobId);
        Assert.Null(run.ProcessName);
        Assert.Matches("^[0-9a-f]{32}$", run.TraceId);
        Assert.NotEqual(hidden.JobId.ToString("N"), run.TraceId);
        Assert.NotEqual(prior.TraceId, run.TraceId);
    }

    [Fact]
    public void FailedScopeLeavesNoSettingsOrLoggerOnTheSameThread()
    {
        // CoreWF can dispatch callbacks to a worker. Force the failure and subsequent read onto one thread.
        var job = JobRuntime.Create(ExecutorFeatureKeys.LogMessage);
        job.Settings = new DictionarySettingsReader(new());
        void Fail()
        {
            using var scope = new RuntimeScope(job.Executor, job.Settings);
            Assert.Same(job.Settings, SuperExtensions.CurrentSettings);
            SuperExtensions.CaptureLogger()("Inside", TraceEventType.Information);
            throw new InvalidOperationException();
        }
        Assert.Throws<InvalidOperationException>(Fail);
        Assert.Null(SuperExtensions.CurrentSettings);
        SuperExtensions.CaptureLogger()("Outside", TraceEventType.Information);
        Assert.Contains("Inside", Assert.Single(job.Messages));
    }

    [Fact]
    public void FailedCallbacksCaptureOnlyTheCurrentJobsSettingsAndLogger()
    {
        static JobRuntime Run(FailingObserver observer)
        {
            var job = JobRuntime.Create(ExecutorFeatureKeys.Settings, ExecutorFeatureKeys.LogMessage);
            job.Settings = new DictionarySettingsReader(new());
            var root = new Sequence { Activities = { new SuperInitialize(), new ReadContext() } };
            var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [observer]);
            invoker.Extensions.Add(job.Executor);
            invoker.Invoke(TimeSpan.FromSeconds(10));
            Assert.Same(job.Settings, Assert.IsType<RunConfiguration>(observer.Settings).Project);
            Assert.Null(SuperExtensions.CurrentSettings);
            return job;
        }

        var first = new FailingObserver();
        var original = Run(first);
        var next = Run(new FailingObserver());
        var originalCount = original.Messages.Count;
        var nextCount = next.Messages.Count;
        Assert.NotNull(first.Log);
        first.Log("First job completion", TraceEventType.Information);
        Assert.Contains("First job completion", Assert.Single(original.Messages.Skip(originalCount)));
        Assert.Equal(nextCount, next.Messages.Count);
    }

    [Fact]
    public void SelfHostedInvocationsGetFreshTracesWithoutSuperInitialize()
    {
        var observer = new Observer();
        var probe = new ReadContext();
        var invoker = new WorkflowInvoker(probe).UseSuperExtensions(probe, [observer]);
        var first = Invoke(invoker, probe, observer);
        var second = Invoke(invoker, probe, observer);

        Assert.Null(first.JobId);
        Assert.Null(first.ProcessName);
        Assert.Equal(Environment.MachineName, first.MachineName);
        Assert.Equal(Environment.UserName, first.UserName);
        Assert.False(string.IsNullOrWhiteSpace(first.SuperVersion));
        Assert.False(string.IsNullOrWhiteSpace(first.WorkflowVersion));
        Assert.Contains(Environment.Version.ToString(), first.DotNetVersion);
        Assert.Matches("^[0-9a-f]{32}$", first.TraceId);
        Assert.NotEqual(Guid.Empty.ToString("N"), first.TraceId);
        Assert.NotEqual(first.TraceId, second.TraceId);
        Assert.NotEqual(first.WorkflowInstanceId, second.WorkflowInstanceId);
    }

    private static RunContext Invoke(WorkflowInvoker invoker, ReadContext probe, Observer observer)
    {
        observer.Calls.Clear();
        invoker.Invoke(TimeSpan.FromSeconds(10));
        var run = Assert.IsType<RunContext>(probe.Run);
        Assert.Equal(probe.InstanceId, run.WorkflowInstanceId);
        Assert.Equal(new[] { "Executing", "Closed" }, observer.Calls.Select(c => c.State));
        Assert.All(observer.Calls, callback =>
        {
            Assert.Same(run, callback.Run);
            Assert.Equal(run.WorkflowInstanceId, callback.WorkflowInstanceId);
        });
        return run;
    }

    private sealed class ReadContext : CodeActivity
    {
        public Guid InstanceId { get; private set; }
        public RunContext? Run { get; private set; }

        protected override void Execute(CodeActivityContext context)
        {
            InstanceId = context.WorkflowInstanceId;
            Run = SuperExtensions.ContextForRun(context);
        }
    }

    private sealed class Observer(Func<Activity, bool>? appliesTo = null) : IActivityExtension
    {
        public string Name => nameof(Observer);
        public List<ExtensionExecutionContext> Calls { get; } = new();
        public bool AppliesTo(Activity activity) => appliesTo?.Invoke(activity) ?? activity is ReadContext;
        public void OnBeforeExecute(ExtensionExecutionContext context) => Calls.Add(context);
        public void OnAfterExecute(ExtensionExecutionContext context) => Calls.Add(context);
    }

    private sealed class FailingObserver : IActivityExtension
    {
        public string Name => nameof(FailingObserver);
        public IActivitiesSettingsReader? Settings { get; private set; }
        public Action<string, TraceEventType>? Log { get; private set; }
        public bool AppliesTo(Activity activity) => activity is ReadContext;
        public void OnBeforeExecute(ExtensionExecutionContext context) { }
        public void OnAfterExecute(ExtensionExecutionContext context)
        {
            Settings = SuperExtensions.CurrentSettings;
            Log = SuperExtensions.CaptureLogger();
            throw new InvalidOperationException("Failed at completion");
        }
    }
}
