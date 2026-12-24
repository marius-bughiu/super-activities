using System.Activities;
using System.Activities.Statements;
using Super.TestFixtures;
using Xunit;

namespace Super.Extensions.Tests
{
    public sealed class WorkflowFaultTests
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OnlyTheMatchingCatchHandlesTheOriginalFault(bool unmatchedInnerCatch)
        {
            var failure = new Fail(new InvalidOperationException("Bad input")) { DisplayName = "Check" };
            Activity inner = new Sequence { Activities = { failure } };
            if (unmatchedInnerCatch) inner = Handle<ArgumentException>(inner);
            var root = Handle<InvalidOperationException>(inner);
            var observer = new Observer();

            Observe(root, observer).Invoke(Timeout);

            var fault = Assert.Single(observer.Faults);
            Assert.True(fault.Handled);
            Assert.Equal(failure.Id, fault.FaultSource.Id);
            Assert.Equal("Check", fault.FaultSource.Name);
            Assert.Equal(FaultKind.System, fault.Kind);
            Assert.Equal(typeof(InvalidOperationException).FullName, fault.Exception.TypeName);
            Assert.Equal("Bad input", fault.Exception.Message);
            observer.AssertOutcome(RunOutcome.Closed);
        }

        [Theory]
        [InlineData("root")]
        [InlineData("nested")]
        [InlineData("unmatched")]
        [InlineData("rethrow")]
        public void UncaughtFaultKeepsItsSourceAndCompletesOnce(string path)
        {
            var error = new InvalidOperationException("Invalid order");
            var failure = new Fail(error);
            var nested = new Sequence { Activities = { failure } };
            Activity root = path switch
            {
                "root" => failure,
                "nested" => nested,
                "unmatched" => Handle<ArgumentException>(nested),
                "rethrow" => Handle<InvalidOperationException>(nested, new Rethrow()),
                _ => throw new ArgumentOutOfRangeException(nameof(path))
            };
            var observer = new Observer();

            var thrown = Assert.Throws<InvalidOperationException>(() => Observe(root, observer).Invoke(Timeout));

            Assert.Same(error, thrown);
            var fault = Assert.Single(observer.Faults);
            Assert.False(fault.Handled);
            Assert.Equal(failure.Id, fault.FaultSource.Id);
            Assert.Equal("Invalid order", fault.Exception.Message);
            observer.AssertOutcome(RunOutcome.Faulted);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ExceptionInCatchDeliversBothFaultsInDecisionOrder(bool caught)
        {
            var original = new Fail(new InvalidOperationException("Original"));
            var replacement = new Fail(new ArgumentException("Replacement"));
            var inner = Handle<InvalidOperationException>(original, replacement);
            var last = new Sequence { DisplayName = "Last" };
            var root = new Sequence { Activities = { caught ? Handle<ArgumentException>(inner) : inner, last } };
            var observer = new Observer();

            var error = Record.Exception(() => Observe(root, observer).Invoke(Timeout));

            Assert.Equal(caught ? null : typeof(ArgumentException), error?.GetType());
            observer.AssertOutcome(caught ? RunOutcome.Closed : RunOutcome.Faulted);
            Assert.Equal(2, observer.Faults.Count);
            var first = observer.Faults.Single(fault => fault.FaultSource.Id == original.Id);
            var second = observer.Faults.Single(fault => fault.FaultSource.Id == replacement.Id);
            Assert.True(first.Handled);
            Assert.Equal(caught, second.Handled);
            Assert.True(first.FirstPropagationRecordNumber < second.FirstPropagationRecordNumber);
            // The inner handler never closes. The replacement ends its interest in the original.
            Assert.Equal(second.FirstPropagationRecordNumber, first.RecordNumber);
            Assert.True(first.RecordNumber < second.RecordNumber);
            Assert.True(second.RecordNumber < observer.Completion.RecordNumber);
        }

        [Fact]
        public void EachOfManyOpenHandlersSettlesItsOwnFault()
        {
            // Every handler starts before the first one ends. They end in the opposite order.
            const int count = 50;
            var ends = Enumerable.Range(0, count + 1).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
            int open = 0;
            var root = new System.Activities.Statements.Parallel();
            for (int i = 0; i < count; i++)
            {
                int index = i;
                var handled = Handle<Exception>(new Fail(new Exception($"{index}")), new Sequence
                {
                    Activities =
                    {
                        new Call(() => { if (++open == count) ends[count].SetResult(); }),
                        new WaitFor(ends[index + 1].Task)
                    }
                });
                // The branch goes on after its handler, so the order of the ends is certain.
                root.Branches.Add(new Sequence { Activities = { handled, new Call(() => ends[index].SetResult()) } });
            }
            var observer = new Observer();

            Observe(root, observer).Invoke(Timeout);

            Assert.Equal(Enumerable.Range(0, count).Reverse().Select(i => $"{i}"), observer.Faults.Select(fault => fault.Exception.Message));
            Assert.All(observer.Faults, fault => Assert.True(fault.Handled));
            observer.AssertOutcome(RunOutcome.Closed);
        }

        [Fact]
        public void AHandlerThatIsCanceledSettlesItsFault()
        {
            int attempts = 0;
            var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Func<bool> first = () =>
            {
                if (++attempts == 2) second.SetResult();
                return attempts == 1;
            };
            var failure = new Fail(new InvalidOperationException());
            var body = new If(new InArgument<bool>(_ => first())) { Then = failure, Else = new Delay { Duration = Timeout * 6 } };
            // The second attempt still waits when the other branch wins.
            var race = new Pick
            {
                Branches =
                {
                    new PickBranch { Trigger = new KeepTrying(body, attempts: 2, succeeds: true) },
                    new PickBranch { Trigger = new WaitFor(second.Task) }
                }
            };
            var observer = new Observer();

            Observe(new Sequence { Activities = { race, new Sequence() } }, observer).Invoke(Timeout);

            Assert.Equal(2, attempts);
            var fault = Assert.Single(observer.Faults);
            Assert.Equal(failure.Id, fault.FaultSource.Id);
            Assert.True(fault.Handled);
            Assert.True(fault.RecordNumber < observer.Completion.RecordNumber);
            observer.AssertOutcome(RunOutcome.Closed);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ARetryScopeSettlesEachFaultBeforeItEnds(bool succeeds)
        {
            var failure = new Fail(new InvalidOperationException("Not yet"));
            var retry = new KeepTrying(failure, attempts: 4, succeeds);
            var observer = new Observer();

            Observe(Handle<InvalidOperationException>(retry), observer).Invoke(Timeout);

            var faults = observer.Faults;
            Assert.Equal(4, faults.Count);
            Assert.All(faults, fault => Assert.True(fault.Handled));
            Assert.Equal(4, faults.Select(fault => fault.FaultSource.InstanceId).Distinct().Count());
            // The scope stays open. The next failure shows that it has dealt with the one before.
            for (int i = 1; i < faults.Count; i++)
                Assert.Equal(faults[i].FirstPropagationRecordNumber, faults[i - 1].RecordNumber);
            Assert.True(faults[^1].RecordNumber < observer.Completion.RecordNumber);
            observer.AssertOutcome(RunOutcome.Closed);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TheExceptionTypeIsKnownOnceAndBeforeItsHandlerRuns(bool rethrow)
        {
            var failure = new Fail(new InvalidOperationException("Bad input")) { DisplayName = "Check" };
            var listener = new TypeListener();
            var root = Handle<InvalidOperationException>(new Sequence { Activities = { failure } },
                rethrow ? new Rethrow { DisplayName = "Handler" } : new Sequence { DisplayName = "Handler" });
            var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [listener]);
            if (rethrow) Assert.Throws<InvalidOperationException>(() => invoker.Invoke(Timeout));
            else invoker.Invoke(Timeout);

            // Directly after the source's own state, without its message and long before the decision.
            Assert.Equal(["Check Faulted", "Check " + typeof(InvalidOperationException).FullName],
                listener.Seen.SkipWhile(entry => entry != "Check Faulted").Take(2));
            Assert.Single(listener.Seen, entry => entry.Contains("Exception"));
            Assert.True(listener.Seen.FindIndex(entry => entry.StartsWith("Handler")) > 1);
        }

        private sealed class TypeListener : IWorkflowEventExtension, IFaultTypeListener
        {
            private readonly Dictionary<string, string> _names = [];
            internal List<string> Seen { get; } = [];
            public string Name => nameof(TypeListener);
            public WorkflowEvents Subscriptions => WorkflowEvents.Faults;
            public bool AppliesTo(Activity activity) => true;
            public void OnActivityStarted(ExtensionExecutionContext context) => Add(context);
            public void OnActivityClosed(ExtensionExecutionContext context) => Add(context);

            private void Add(ExtensionExecutionContext context)
            {
                _names[context.Activity.InstanceId] = context.Activity.Name;
                Seen.Add($"{context.Activity.Name} {context.State}");
            }

            void IFaultTypeListener.OnFaultPropagated(FaultPropagatedEvent e) =>
                Seen.Add($"{_names[e.InstanceId]} {e.ExceptionType}");
        }

        [Fact]
        public void ExplicitTerminationHasNoUnhandledFault()
        {
            var root = new Sequence { Activities = { new TerminateWorkflow { Reason = "Stop" } } };
            var observer = new Observer();

            Assert.Throws<WorkflowTerminatedException>(() => Observe(root, observer).Invoke(Timeout));

            Assert.Empty(observer.Faults);
            observer.AssertOutcome(RunOutcome.Terminated);
        }

        [Fact]
        public void AnUnrelatedExceptionWithTheSameShortNameIsASystemFault()
        {
            var observer = new Observer();

            Observe(Handle<Exception>(new Fail(new BusinessRuleException())), observer).Invoke(Timeout);

            Assert.Equal(FaultKind.System, Assert.Single(observer.Faults).Kind);
        }

        private sealed class BusinessRuleException : Exception;

        [Fact]
        public void ReusingAnExceptionAndDefinitionInALoopKeepsBothSourceInstances()
        {
            var failure = new Fail(new UiPath.Core.BusinessRuleException("Order rejected"));
            var root = new ForEach<int>
            {
                Values = new InArgument<IEnumerable<int>>(_ => new[] { 1, 2 }),
                Body = new ActivityAction<int> { Handler = Handle<Exception>(failure) }
            };
            var observer = new Observer();

            Observe(root, observer).Invoke(Timeout);

            Assert.Equal(2, observer.Faults.Count);
            Assert.NotEqual(observer.Faults[0].FaultSource.InstanceId, observer.Faults[1].FaultSource.InstanceId);
            Assert.All(observer.Faults, fault =>
            {
                Assert.True(fault.Handled);
                Assert.Equal(failure.Id, fault.FaultSource.Id);
                Assert.Equal(FaultKind.Business, fault.Kind);
                Assert.Equal("UiPath.Core.BusinessRuleException", fault.Exception.TypeName);
            });
            observer.AssertOutcome(RunOutcome.Closed);
        }

        [Theory]
        [InlineData("Check", true)]
        [InlineData("Private: Check", false)]
        public void PrivateOrExcludedFaultsOmitMessages(string name, bool isPrivate)
        {
            var failure = new Fail(new InvalidOperationException("Withheld")) { DisplayName = name, Private = isPrivate };
            var observer = new Observer();

            Observe(Handle<Exception>(failure), observer).Invoke(Timeout);

            Assert.Null(Assert.Single(observer.Faults).Exception.Message);
        }

        [Fact]
        public void FaultMessagesHonorProjectRedactionRules()
        {
            var error = new InvalidOperationException("""{"account":"sample","reason":"invalid"}""");
            var root = Handle<Exception>(new Fail(error));
            var observer = new Observer();
            var settings = new DictionarySettingsReader(new Dictionary<string, object>
            {
                [SuperExtensionsSettingKeys.SensitiveNames] = "account"
            });

            new WorkflowInvoker(root).UseSuperExtensions(root, [observer], projectSettings: settings).Invoke(Timeout);

            var message = Assert.Single(observer.Faults).Exception.Message;
            Assert.Contains(ValueRedaction.RedactedValue, message);
            Assert.Contains("invalid", message);
            Assert.DoesNotContain("sample", message);
        }

        [Theory]
        [InlineData("mask", "Declined 411111******1111")]
        [InlineData("drop", null)]
        public void FaultMessagesAndSourceNamesUseTheSameDetectors(string mode, string? expected)
        {
            var failure = new Fail(new InvalidOperationException("Declined 4111111111111111"))
                { DisplayName = "Order buyer@example.org" };
            var root = Handle<Exception>(failure);
            var observer = new Observer();
            var settings = new DictionarySettingsReader(new()
            {
                [SuperExtensionsSettingKeys.RedactionPolicy] = System.Text.Json.JsonSerializer.Serialize(new { mode })
            });
            new WorkflowInvoker(root).UseSuperExtensions(root, [observer], projectSettings: settings).Invoke(Timeout);
            var fault = Assert.Single(observer.Faults);
            Assert.Equal(expected, fault.Exception.Message);
            Assert.DoesNotContain("buyer", fault.FaultSource.Name);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AHandlerBindingNewSettingsCannotExportAnEarlierMessage(bool initialize)
        {
            var host = JobRuntime.Create(UiPath.Robot.Activities.Api.ExecutorFeatureKeys.Settings);
            host.Settings = new DictionarySettingsReader(new()
            {
                [SuperExtensionsSettingKeys.RedactionPolicy] = """{"mode":"drop","patterns":["internal"]}"""
            });
            var observer = new Observer();
            var root = Handle<Exception>(new Fail(new Exception("internal")),
                initialize ? new SuperInitialize() : new ReadSettings());
            var invoker = Observe(root, observer);
            invoker.Extensions.Add(host.Executor);
            invoker.Invoke(Timeout);
            var fault = Assert.Single(observer.Faults);
            Assert.True(fault.Handled);
            Assert.Null(fault.Exception.Message);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AMessageFromBeforeANewCredentialIsWithheld(bool learn)
        {
            // Nothing else than the listener is registered. The message was cut, so it holds a part of the credential.
            var credential = "late-canary" + new string('x', 4000);
            var root = Handle<InvalidOperationException>(new Fail(new InvalidOperationException("Failed " + credential)),
                learn ? new LearnCredential(credential) : new Sequence());
            var observer = new Observer();
            Observe(root, observer).Invoke(Timeout);
            var fault = Assert.Single(observer.Faults);
            Assert.True(fault.Handled);
            if (learn) Assert.Null(fault.Exception.Message);
            else Assert.StartsWith("Failed late-canary", fault.Exception.Message);
        }

        private sealed class LearnCredential(string value) : CodeActivity
        {
            protected override void Execute(CodeActivityContext context) =>
                ((RunConfiguration)SuperExtensions.SettingsForRun(context)).Protect(value);
        }

        private sealed class ReadSettings : CodeActivity
        {
            protected override void Execute(CodeActivityContext context) => SuperExtensions.SettingsForRun(context);
        }

        private static WorkflowInvoker Observe(Activity root, Observer observer)
            => new WorkflowInvoker(root).UseSuperExtensions(root, [observer]);

        private static TryCatch Handle<T>(Activity child, Activity? handler = null) where T : Exception => new()
        {
            Try = child,
            Catches = { new Catch<T> { Action = new ActivityAction<T> { Handler = handler ?? new Sequence() } } }
        };

        private sealed class Call(Action act) : CodeActivity
        {
            protected override void Execute(CodeActivityContext context) => act();
        }

        private sealed class WaitFor(Task task) : AsyncCodeActivity
        {
            protected override IAsyncResult BeginExecute(AsyncCodeActivityContext context, AsyncCallback callback, object? state)
            {
                var result = task.ContinueWith(static (_, _) => { }, state, TaskScheduler.Default);
                _ = result.ContinueWith(done => callback(done), TaskScheduler.Default);
                return result;
            }

            protected override void EndExecute(AsyncCodeActivityContext context, IAsyncResult result) { }
        }

        private sealed class Fail(Exception error) : CodeActivity
        {
            public bool Private { get; init; }
            protected override void Execute(CodeActivityContext context) => throw error;
        }

        private sealed class Observer : IWorkflowEventExtension
        {
            private readonly List<WorkflowEvent> _events = [];
            private readonly List<long> _delivery = [];
            public IReadOnlyList<ActivityFaultEvent> Faults => _events.OfType<ActivityFaultEvent>().ToArray();
            public RunCompletedEvent Completion => Assert.IsType<RunCompletedEvent>(_events[^1]);
            public string Name => nameof(Observer);
            public WorkflowEvents Subscriptions => WorkflowEvents.Lifecycle | WorkflowEvents.Faults | WorkflowEvents.Hierarchy;
            public bool AppliesTo(Activity activity) => true;
            public void OnActivityStarted(ExtensionExecutionContext context) => _delivery.Add(context.RecordNumber);
            public void OnActivityClosed(ExtensionExecutionContext context) => _delivery.Add(context.RecordNumber);
            public void OnActivityScheduled(ActivityScheduledEvent e) => _delivery.Add(e.RecordNumber);
            public void OnRunStarted(WorkflowEvent e) => Record(e);
            public void OnActivityFaulted(ActivityFaultEvent e) => Record(e);
            public void OnRunCompleted(RunCompletedEvent e) => Record(e);

            private void Record(WorkflowEvent e)
            {
                _delivery.Add(e.RecordNumber);
                _events.Add(e);
            }

            public void AssertOutcome(RunOutcome outcome)
            {
                Assert.Equal(Faults.Count + 2, _events.Count);
                var start = Assert.IsType<WorkflowEvent>(_events[0]);
                var end = Completion;
                Assert.Equal(outcome, end.Outcome);
                Assert.Same(start.Run, end.Run);
                Assert.True(_delivery.Count > _events.Count);
                Assert.Equal(_delivery.Order(), _delivery);
                Assert.All(Faults, fault =>
                {
                    Assert.Same(start.Run, fault.Run);
                    Assert.Equal(DateTimeKind.Utc, fault.EventTime.Kind);
                    Assert.Equal(DateTimeKind.Utc, fault.DecisionTime.Kind);
                    Assert.InRange(fault.FirstPropagationRecordNumber, start.RecordNumber + 1, fault.RecordNumber - 1);
                    Assert.InRange(fault.RecordNumber, fault.FirstPropagationRecordNumber + 1, end.RecordNumber);
                });
            }
        }
    }
}

namespace UiPath.Core
{
    // Keep UiPath.System.Activities out of the test dependency graph.
    internal sealed class BusinessRuleException(string message) : Exception(message);
}
