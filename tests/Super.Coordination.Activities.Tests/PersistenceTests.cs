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
            new RunJob { DisplayName = "Save", Mode = RunMode.Suspend },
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

        [Fact]
        public async Task ActivityThatOnlySuspendsInAnotherModeIsAllowed()
        {
            await Run(Lock(new RunJob { Mode = RunMode.Background })).Succeeds();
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
            Assert.Contains("cannot be suspended while it holds a lock from Acquire Lock", error.ToString());
            // The engine aborts the workflow without disposing its extensions, so the lock ends with the process.
            Assert.Equal(1, _server.Holders);
            _server.Restart();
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

        public enum RunMode { Background, Suspend }

        [PersistentActivity]
        [ValidatePersistenceDependsOn(nameof(Mode), nameof(RunMode.Suspend))]
        private sealed class RunJob : CodeActivity
        {
            public RunMode Mode { get; set; }
            protected override void Execute(CodeActivityContext context) { }
        }
    }
}

// UiPath marks every activity that suspends the job with these names. See docs/coordination.md.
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
