using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using Super.TestFixtures;
using UiPath.Activities.Contracts.Persistence;
using UiPath.Platform.Attributes;
using Xunit;
using static Super.Coordination.Activities.Tests.Make;

namespace Super.Coordination.Activities.Tests
{
    /// <summary>A job that holds a permit is never suspended and never hangs while it tries.</summary>
    public sealed class PersistenceTests
    {
        private readonly TestServer _server = new();
        private readonly MemoryInstanceStore _store = new();

        private Job Run(Activity workflow) => new Job(workflow, _server, store: _store).Start();

        public static TheoryData<Activity> Suspending => new()
        {
            new Persist { DisplayName = "Save" },
            new WaitForTask { DisplayName = "Save" },
            new RunJob { DisplayName = "Save", ExecutionMode = JobExecutionMode.Suspend },
            new Sequence { Activities = { new If(true) { Then = new TryCatch { Finally = new WaitForTask { DisplayName = "Save" } } } } },
            Ready(new SemaphoreScope { Resource = "inner", DisplayName = "Lock Scope", Body = Body(new WaitForTask { DisplayName = "Save" }) })
        };

        [Theory]
        [MemberData(nameof(Suspending))]
        public void ActivityThatSuspendsIsRejectedBeforeTheWorkflowStarts(Activity activity)
        {
            var error = Assert.Throws<InvalidWorkflowException>(() => Run(Lock(activity)));
            Assert.Contains("'Lock Scope' cannot contain 'Save', because a job cannot be suspended while it holds a lock.", error.Message);
            Assert.Empty(_server.Opened);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task HostWithoutConstraintsRejectsItBeforeTakingTheLock(bool persist)
        {
            var scope = Lock(persist ? new Persist() : new WaitForTask());
            var constraints = typeof(Activity).GetProperty("Constraints", BindingFlags.Instance | BindingFlags.NonPublic)!;
            ((System.Collections.IList)constraints.GetValue(scope)!).Clear();
            var error = await Run(scope).Fails<InvalidOperationException>();
            Assert.Contains("cannot be suspended while it holds a lock", error.Message);
            Assert.Empty(_server.Opened);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ScopesWithSharedStateRejectItToo(bool constraints)
        {
            foreach (var scope in new Activity[] { Limit(new Persist { DisplayName = "Save" }), Circuit(new Persist { DisplayName = "Save" }) })
            {
                if (!constraints)
                    ((System.Collections.IList)typeof(Activity).GetProperty("Constraints", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scope)!).Clear();
                var message = constraints ? Assert.Throws<InvalidWorkflowException>(() => Run(scope)).Message
                    : (await Run(scope).Fails<InvalidOperationException>()).Message;
                Assert.Contains($"'{scope.DisplayName}' cannot contain 'Save', because a job cannot be suspended while this scope runs.", message);
            }
            Assert.Empty(_server.Opened);
            await Run(new Sequence { Activities = { new Persist(), Circuit(Limit(Step(() => { }))), new Persist() } }).Succeeds();
        }

        [Theory]
        [InlineData(JobExecutionMode.None)]
        [InlineData(JobExecutionMode.Busy)]
        public async Task ActivityThatOnlySuspendsInAnotherModeIsAllowed(JobExecutionMode mode)
        {
            await Run(Lock(new RunJob { ExecutionMode = mode })).Succeeds();
        }

        [Fact]
        public async Task SuspendsBeforeAndAfterTheScope()
        {
            var ran = false;
            await Run(new Sequence { Activities = { new Persist(), Lock(Step(() => ran = true)), new Persist() } }).Succeeds();
            Assert.True(ran);
        }

        [Fact]
        public async Task WaitForAnExternalSignalKeepsTheJobInMemoryUntilTheScopeEnds()
        {
            // Such a wait looks like a Delay to the engine. It is allowed, but the host cannot unload the job.
            var job = Run(new Sequence { Activities = { Lock(new WaitForSignal()), new WaitForSignal() } });
            await ManualClock.Eventually(() => job.App.GetBookmarks().Any(mark => mark.BookmarkName == WaitForSignal.BookmarkName));
            Assert.Throws<TimeoutException>(() => job.App.Persist(TimeSpan.FromMilliseconds(200)));
            Assert.False(job.Persistable.IsCompleted);
            Assert.Equal(BookmarkResumptionResult.Success, job.App.ResumeBookmark(WaitForSignal.BookmarkName, null, Job.Limit));
            await job.Persistable.WaitAsync(Job.Limit);
            Assert.Equal(0, _server.Holders);
            Assert.Equal(BookmarkResumptionResult.Success, job.App.ResumeBookmark(WaitForSignal.BookmarkName, null, Job.Limit));
            await job.Succeeds();
        }

        [Fact]
        public async Task DelayInTheBodyWorks()
        {
            await Run(Lock(new Delay { Duration = TimeSpan.FromMilliseconds(50) })).Succeeds();
        }

        [Fact]
        public async Task HeldLockFromAcquireLockStopsTheSuspendWithAClearError()
        {
            var handle = new Variable<LockHandle?>("handle");
            var acquire = Ready(new AcquireLock { Resource = "ledger", Handle = new OutArgument<LockHandle?>(handle) });
            var job = Run(new Sequence { Variables = { handle }, Activities = { acquire, new Persist(), Step(() => Assert.Fail("Suspended.")) } });
            var error = await Assert.ThrowsAnyAsync<Exception>(() => job.Completed);
            // The same error stops a handle on its way to an isolated workflow, which gets a serialized copy.
            Assert.Contains("A job that holds a lock from Acquire Lock cannot be suspended or pass its handle to an " +
                "isolated workflow. Run Release Lock first.", error.ToString());
            await ManualClock.Eventually(() => _server.Holders == 0 && _server.AllClosed);
        }

        [Fact]
        public async Task ReleasedHandleSurvivesASuspendedJob()
        {
            var handle = new Variable<LockHandle?>("handle");
            Activity Workflow() => new Sequence
            {
                Variables = { handle },
                Activities =
                {
                    Ready(new AcquireLock { Resource = "ledger", Handle = new OutArgument<LockHandle?>(handle) }),
                    new ReleaseLock { Handle = new InArgument<LockHandle?>(handle) },
                    new WaitForSignal(),
                    new ReleaseLock { Handle = new InArgument<LockHandle?>(handle) }
                }
            };
            var workflow = Workflow();
            var first = new Job(workflow, _server, store: _store).Start();
            await first.Persistable.WaitAsync(Job.Limit);
            first.App.Unload(Job.Limit);
            var second = new Job(workflow, _server, store: _store);
            second.App.Load(first.App.Id, Job.Limit);
            Assert.Equal(BookmarkResumptionResult.Success, second.App.ResumeBookmark(WaitForSignal.BookmarkName, null, Job.Limit));
            await second.Succeeds();
            Assert.Equal(1, _server.Releases);
        }

        [PersistentActivity]
        private sealed class WaitForTask : NativeActivity
        {
            protected override bool CanInduceIdle => true;
            protected override void Execute(NativeActivityContext context) => context.CreateBookmark("task");
        }

        public enum JobExecutionMode { None, Busy, Suspend }

        [PersistentActivity]
        [ValidatePersistenceDependsOn("ExecutionMode", "Suspend")]
        private sealed class RunJob : CodeActivity
        {
            public JobExecutionMode ExecutionMode { get; set; }
            protected override void Execute(CodeActivityContext context) { }
        }
    }
}

// The names and Run Job's values come from the metadata of UiPath.Persistence.Activities 1.13.0 and
// UiPath.System.Activities 26.12.0. See docs/coordination-stores.md for how to check a later version.
namespace UiPath.Activities.Contracts.Persistence
{
    [AttributeUsage(AttributeTargets.Class)]
    internal sealed class PersistentActivityAttribute : Attribute;
}

namespace UiPath.Platform.Attributes
{
    [AttributeUsage(AttributeTargets.Class)]
    internal sealed class ValidatePersistenceDependsOnAttribute(string property, string value) : Attribute
    {
        public string Property => property;
        public string Value => value;
    }
}
