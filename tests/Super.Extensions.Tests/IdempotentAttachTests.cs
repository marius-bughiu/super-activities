using System.Activities;
using System.Activities.Expressions;
using System.Activities.Statements;
using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Super.TestFixtures;
using UiPath.Robot.Activities.Api;
using Xunit;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions.Tests;

/// <summary>
/// Super Initialize runs again in REFramework's Init state, in loops and in invoked entry points. A
/// workflow must keep the original dispatcher and its sealed selection of extensions across repeats.
/// </summary>
public sealed class IdempotentAttachTests : IDisposable
{
    private const string Repeat = "Super Initialize ran again in this workflow";
    private readonly RecordingExtension _recording = new();
    private readonly IExecutorRuntime _host = DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();

    public IdempotentAttachTests()
    {
        SuperExtensions.Clear();
        SuperExtensions.Register(_recording);
        AttachStatusStore.Last = null;
    }

    public void Dispose()
    {
        LiveExecutionHook.Resolver = ReflectionHookMemberResolver.Instance;
        CollidingDisposableExtension.DisposeException = null;
        SuperExtensions.Clear();
        AttachStatusStore.Last = null;
    }

    private RecordingExecutorRuntime Host => (RecordingExecutorRuntime)(object)_host;

    private List<string> Verbose => Host.Entries.Where(e => e.Level == TraceEventType.Verbose).Select(e => e.Message).ToList();

    private List<string> Warnings => Host.Entries
        .Where(e => e.Level == TraceEventType.Warning)
        .Select(e => e.Message)
        .ToList();

    private int Recorded(string name, string state) => _recording.Events.Count(e => e.Name == name && e.State == state);

    private static WriteMessage Greeting(string name) => new() { DisplayName = name, Message = new InArgument<string>("hi") };

    private void Run(Activity root)
    {
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(_host); // the Robot provides IExecutorRuntime as a workflow extension
        invoker.Invoke(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void ReFrameworkInitState_EnteredThreeTimes_RecordsEveryActivityOnce()
    {
        // REFramework's shape: Init runs Super Initialize, and a system exception in Process goes back to Init.
        var retries = new Variable<int>("retries");
        var init = new State
        {
            DisplayName = "Initialization",
            Entry = new Sequence { Activities = { new SuperInitialize(), Greeting("InitWork") } },
        };
        var process = new State
        {
            DisplayName = "Process Transaction",
            Entry = new Assign<int> { To = new OutArgument<int>(retries), Value = new InArgument<int>(ctx => retries.Get(ctx) + 1) },
        };
        var end = new State { DisplayName = "End Process", IsFinal = true };
        init.Transitions.Add(new Transition { DisplayName = "Success", To = process });
        process.Transitions.Add(new Transition { DisplayName = "System Exception", To = init, Condition = new LambdaValue<bool>(ctx => retries.Get(ctx) < 3) });
        process.Transitions.Add(new Transition { DisplayName = "Done", To = end, Condition = new LambdaValue<bool>(ctx => retries.Get(ctx) >= 3) });
        var machine = new StateMachine { DisplayName = "Main", InitialState = init, Variables = { retries } };
        machine.States.Add(init);
        machine.States.Add(process);
        machine.States.Add(end);

        Run(machine);

        // One dispatcher: 3 entries give 3 events each, not 1 + 2 + 3.
        Assert.Equal(3, Recorded("InitWork", "Executing"));
        Assert.Equal(3, Recorded("InitWork", "Closed"));
        Assert.Single(Verbose, m => m.Contains(Repeat));
        Assert.Equal(SuperAttachState.Attached, AttachStatusStore.Last!.State);
        Assert.Empty(Warnings);
    }

    [Fact]
    public void SuperInitializeInALoop_AttachesOnce_AndCreatesNoExtraExtensions()
    {
        var i = new Variable<int>("i");
        var root = new Sequence
        {
            Variables = { i },
            Activities =
            {
                new While
                {
                    Condition = new LambdaValue<bool>(ctx => i.Get(ctx) < 100),
                    Body = new Sequence
                    {
                        Activities =
                        {
                            new SuperInitialize(),
                            Greeting("Iteration"),
                            new Assign<int> { To = new OutArgument<int>(i), Value = new InArgument<int>(ctx => i.Get(ctx) + 1) },
                        },
                    },
                },
            },
        };
        int constructed = CountingExtension.Constructed;

        Run(root);

        Assert.Equal(100, Recorded("Iteration", "Closed"));
        Assert.Equal(constructed, CountingExtension.Constructed);
        Assert.Single(Verbose, m => m.Contains(Repeat));
        Assert.Single(Host.Messages, m => m.Contains("extension inventory", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(Warnings);
    }

    [Fact]
    public void UseSuperExtensions_WithSuperInitialize_DeliversEachEventOnce()
    {
        SuperExtensions.Clear();
        var root = new Sequence { Activities = { new SuperInitialize(), new SuperInitialize(), Greeting("Greet") } };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [_recording]);
        invoker.Extensions.Add(_host);

        invoker.Invoke(TimeSpan.FromSeconds(30));

        Assert.Equal(1, Recorded("Greet", "Executing"));
        Assert.Equal(1, Recorded("Greet", "Closed"));

        Assert.Empty(SuperExtensions.All);
        Assert.Single(Verbose, m => m.Contains("UseSuperExtensions"));
        Assert.Single(Verbose, m => m.Contains(Repeat));
        Assert.Equal(SuperAttachState.Attached, AttachStatusStore.Last!.State);
        Assert.Empty(Warnings);
    }

    [Fact]
    public void UseSuperExtensions_SnapshotsTheSelectionForEachHost()
    {
        var root = new Sequence { Activities = { new SuperInitialize(), Greeting("Greet") } };
        var original = new RecordingExtension();
        var replacement = new RecordingExtension();
        var extensions = new List<IActivityExtension> { original };
        var first = new WorkflowInvoker(root).UseSuperExtensions(root, extensions);
        extensions[0] = replacement;
        var second = new WorkflowInvoker(root).UseSuperExtensions(root, extensions);
        extensions.Clear();

        first.Invoke(TimeSpan.FromSeconds(30));
        Assert.Single(original.Events, e => e.State == "Closed");
        Assert.Empty(replacement.Events);
        second.Invoke(TimeSpan.FromSeconds(30));
        Assert.Single(original.Events, e => e.State == "Closed");
        Assert.Single(replacement.Events, e => e.State == "Closed");
        Assert.Empty(_recording.Events);
    }

    [Fact]
    public void Dispatcher_CannotReplaceItsSealedSelection()
    {
        var dispatcher = new ExtensionDispatchTrackingParticipant(new Sequence(), captureArguments: false);
        var registry = ExtensionDiscovery.Discover([]);
        dispatcher.Initialize(registry, Guid.NewGuid(), JobInformation.Empty, null, null);

        Assert.Throws<InvalidOperationException>(() => dispatcher.Initialize(ExtensionRegistry.ForHost([]), Guid.NewGuid(), JobInformation.Empty, null, null));
        Assert.Same(registry, dispatcher.Extensions);
        Assert.Throws<NotSupportedException>(() => ((IList<IActivityExtension>)dispatcher.Extensions).Clear());
        Assert.Same(_recording, Assert.Single(dispatcher.Extensions));
    }

    [Fact]
    public void AttachToCurrentWorkflow_CalledTwice_AttachesOnce()
    {
        Run(new Sequence { Activities = { new AttachTwice(), Greeting("Greet") } });

        Assert.Equal(1, Recorded("Greet", "Closed"));
    }

    [Fact]
    public void ConcurrentWorkflows_EachGetExactlyOneDispatcher()
    {
        var recorder = new ConcurrentRecordingExtension("Concurrent");
        SuperExtensions.Register(recorder);
        var labels = new[] { "A", "B", "C", "D" };
        var failures = new ConcurrentQueue<Exception>();
        using var done = new CountdownEvent(labels.Length);

        // Every workflow attaches, then waits until all have attached, then runs Super Initialize again: each
        // repeat comes after the other workflows' attaches, which a registry that remembers only the last
        // attached workflow would get wrong.
        using var allAttached = new Barrier(labels.Length);
        var apps = labels.Select(label =>
        {
            var app = new WorkflowApplication(new Sequence
            {
                Activities = { new SuperInitialize(), new WaitForAll { Barrier = allAttached }, new SuperInitialize(), new Beacon { DisplayName = label } },
            });
            app.Completed = e =>
            {
                if (e.CompletionState != ActivityInstanceState.Closed)
                {
                    failures.Enqueue(e.TerminationException ?? new InvalidOperationException($"{label} ended {e.CompletionState}"));
                }
                done.Signal();
            };
            app.Aborted = e =>
            {
                failures.Enqueue(e.Reason);
                done.Signal();
            };
            return app;
        }).ToList();

        apps.ForEach(app => app.Run());

        Assert.True(done.Wait(TimeSpan.FromSeconds(30)));
        Assert.Empty(failures);
        foreach (var label in labels)
        {
            // Exactly one: two dispatchers would give 2, a process-wide "attached" flag 0 for all but one.
            Assert.Single(recorder.Events, e => e.Name == label && e.State == "Closed");
        }
        Assert.Equal(labels.Length, recorder.Events.Select(e => e.WorkflowInstanceId).Distinct().Count());
    }

    [Fact]
    public void TwoSuperInitialize_WithAnAlwaysThrowingExtension_DisableItOnce()
    {
        // Found while reviewing FND-03: two dispatchers meant two circuit breakers, twice the warnings.
        var bad = new ThrowingExtension("AlwaysThrows", FailAt.OnActivityStarted);
        SuperExtensions.Register(bad);
        var root = new Sequence { Activities = { new SuperInitialize(), new SuperInitialize() } };
        for (int n = 0; n < ExtensionFailureTracker.DefaultThreshold + 5; n++)
        {
            root.Activities.Add(Greeting($"Message {n}"));
        }

        Run(root);

        var warnings = Warnings.Where(w => w.Contains("'AlwaysThrows'")).ToList();
        Assert.Single(warnings, w => w.Contains("disabled for the rest of this run"));
        Assert.True(warnings.Count <= ExtensionFailureTracker.DefaultThreshold + 1, $"{warnings.Count} warnings");
        Assert.Equal(ExtensionFailureTracker.DefaultThreshold, bad.Calls);
    }

    [Fact]
    public void FailedAttach_IsNotRecorded_SoALaterSuperInitializeAttaches()
    {
        LiveExecutionHook.Resolver = new FaultyResolver(missing: "_trackingProvider");

        Run(new Sequence { Activities = { new FallbackInitialize(), new RestoreResolver(), new FallbackInitialize(), Greeting("Greet") } });

        Assert.Equal(1, Recorded("Greet", "Closed"));
        Assert.Equal(SuperAttachState.Attached, AttachStatusStore.Last!.State);
        Assert.Single(Warnings, w => w.Contains("could not attach to this workflow"));
        Assert.DoesNotContain(Verbose, m => m.Contains(Repeat));
    }

    [Fact]
    public void HookThatCannotReachTheWorkflow_DoesNotChangeTheHostRegistrations()
    {
        LiveExecutionHook.Resolver = new FaultyResolver(missing: "_host");

        Run(new Sequence { Activities = { new FallbackInitialize(), Greeting("Greet") } });

        Assert.Equal(SuperAttachState.Failed, AttachStatusStore.Last!.State);
        Assert.Equal("ActivityExecutor._host", AttachStatusStore.Last.Member);
        Assert.Same(_recording, Assert.Single(SuperExtensions.All));
        Assert.Empty(_recording.Events);
    }

    [Fact]
    public async Task ConcurrentDiscovery_CreatesOneInstancePerRun()
    {
        const int threads = 8;
        var package = EmitPackage(typeof(CountingExtension));
        int constructed = CountingExtension.Constructed;
        using var start = new Barrier(threads);
        var workers = Enumerable.Range(0, threads).Select(_ => Task.Factory.StartNew(() =>
        {
            Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(10)));
            var extensions = ExtensionDiscovery.Discover([package, package]);
            return Assert.Single(extensions.OfType<CountingExtension>());
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();

        var instances = await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(threads, CountingExtension.Constructed - constructed);
        Assert.Equal(threads, instances.Distinct().Count());
        Assert.Same(_recording, Assert.Single(SuperExtensions.All));
    }

    [Fact]
    public void SameDefinition_RunTwice_AttachesInEachRun()
    {
        // One dispatcher per workflow instance, not per workflow definition: a reused invoker attaches again.
        var root = new Sequence { Activities = { new SuperInitialize(), Greeting("Greet") } };
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add(_host);

        invoker.Invoke(TimeSpan.FromSeconds(30));
        invoker.Invoke(TimeSpan.FromSeconds(30));

        Assert.Equal(2, Recorded("Greet", "Closed"));
        Assert.DoesNotContain(Verbose, m => m.Contains(Repeat));
    }

    [Fact]
    public void WorkflowRunAsItsOwnInstance_GetsItsOwnDispatcher()
    {
        var child = new Sequence { Activities = { new SuperInitialize(), Greeting("Child") } };

        Run(new Sequence { Activities = { new SuperInitialize(), new InvokeNested { Child = child }, Greeting("Parent") } });

        // The parent's dispatcher can't see the nested instance's records, so its own delivers them, once.
        Assert.Equal(1, Recorded("Child", "Closed"));
        Assert.Equal(1, Recorded("Parent", "Closed"));
        Assert.DoesNotContain(Verbose, m => m.Contains(Repeat));
    }

    [Fact]
    public void AttachToCurrentWorkflow_ThenSuperInitialize_KeepsTheOriginalDispatcher()
    {
        SuperExtensions.Register(new CountingExtension());
        int closed = CountingExtension.ClosedEvents;

        Run(new Sequence { Activities = { new AttachOnce(), new SuperInitialize(), new Beacon { DisplayName = CountingExtension.Target } } });

        Assert.Equal(1, CountingExtension.ClosedEvents - closed);
        Assert.Single(Verbose, m => m.Contains(Repeat));
    }

    [Fact]
    public void RepeatedSuperInitialize_DoesNotActivateAnAssemblyLoadedMidRun()
    {
        var load = new LoadLateExtensionAssembly();
        int constructed = CountingExtension.Constructed;

        Run(new Sequence { Activities = { new SuperInitialize(), load, new SuperInitialize(), Greeting("Greet") } });

        Assert.NotNull(load.Package);
        Assert.Equal(constructed, CountingExtension.Constructed);
        Assert.Equal(1, Recorded("Greet", "Closed"));
    }

    [Fact]
    public void UseSuperExtensionsWithoutCapture_WarnsOnce_WhenAnExtensionAsksForArguments()
    {
        SuperExtensions.Clear();
        var root = new Sequence { Activities = { new SuperInitialize(), new SuperInitialize(), Greeting("Greet") } };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [_recording, new ArgumentHungryExtension("Hungry")]);
        invoker.Extensions.Add(_host);

        invoker.Invoke(TimeSpan.FromSeconds(30));

        var warning = Assert.Single(Warnings);
        Assert.Contains("'Hungry' ask for argument values", warning);
        Assert.Contains("Pass captureArguments: true to UseSuperExtensions", warning);
        Assert.Equal(1, Recorded("Greet", "Closed"));
    }

    [Fact]
    public void UseSuperExtensionsWithCapture_DoesNotWarn()
    {
        SuperExtensions.Clear();
        var root = new Sequence { Activities = { new SuperInitialize(), Greeting("Greet") } };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [_recording, new ArgumentHungryExtension("Hungry")], captureArguments: true);
        invoker.Extensions.Add(_host);

        invoker.Invoke(TimeSpan.FromSeconds(30));

        Assert.Empty(Warnings);
        Assert.Equal(1, Recorded("Greet", "Closed"));
    }

    [Fact]
    public void EarlierAttachWithoutCapture_Warns_WhenSuperInitializeWantsArguments()
    {
        SuperExtensions.Register(new ArgumentHungryExtension("Hungry"));

        Run(new Sequence { Activities = { new AttachOnce(), new SuperInitialize(), Greeting("Greet") } });

        var warning = Assert.Single(Warnings);
        Assert.Contains("'Hungry' ask for argument values", warning);
        Assert.Contains("AttachToCurrentWorkflow without captureArguments", warning);
    }

    [Fact]
    public void SuperInitializeFirst_CapturesArguments_WithoutWarning()
    {
        SuperExtensions.Register(new ArgumentHungryExtension("Hungry"));

        Run(new Sequence { Activities = { new SuperInitialize(), new SuperInitialize(), Greeting("Greet") } });

        Assert.Empty(Warnings);
        Assert.Equal(1, Recorded("Greet", "Closed"));
    }

    [Fact]
    public void Discovery_OnlyReadsDeclarationAttributesAndCachesTheResult()
    {
        var package = new PackageMetadata();

        ExtensionDiscovery.Discover([package]);
        SuperExtensions.Clear();
        ExtensionDiscovery.Discover([package]);

        Assert.Equal(1, package.DeclarationReads);
        Assert.Equal(0, package.TypeEnumerations);
    }

    [Fact]
    public void Discovery_ContinuesAfterUnreadableMetadataAndRethrowsFatalFailures()
    {
        using var scope = new RuntimeScope(_host);
        var broken = new PackageMetadata { Failure = new FileNotFoundException("missing dependency") };
        var valid = EmitPackage(typeof(CountingExtension));

        var extensions = ExtensionDiscovery.Discover([broken, valid]);

        Assert.Single(extensions.OfType<CountingExtension>());
        var warning = Assert.Single(Warnings);
        Assert.Contains(broken.GetName().Name!, warning);
        Assert.Contains("FileNotFoundException", warning);
        broken.Failure = null;
        ExtensionDiscovery.Discover([broken]);
        ExtensionDiscovery.Discover([broken]);
        Assert.Equal(2, broken.DeclarationReads);
        Assert.Single(Warnings);
        var fatal = new PackageMetadata { Failure = new OutOfMemoryException("test: out of memory") };
        Assert.Throws<OutOfMemoryException>(() => ExtensionDiscovery.Discover([fatal]));
    }

    private sealed class PackageMetadata : Assembly
    {
        public int DeclarationReads { get; private set; }
        public int TypeEnumerations { get; private set; }
        public Exception? Failure { get; set; }

        public override AssemblyName GetName(bool copiedName) => new("Super.Extensions.Tests.Metadata");

        public override object[] GetCustomAttributes(Type attributeType, bool inherit)
        {
            if (attributeType == typeof(SuperExtensionAttribute)) DeclarationReads++;
            if (Failure != null) throw Failure;
            return Array.Empty<SuperExtensionAttribute>();
        }

        public override Type[] GetTypes()
        {
            TypeEnumerations++;
            return [];
        }
    }

    [Fact]
    public void Discovery_RechecksTheAllowListForEachRunBeforeConstructing()
    {
        var package = EmitPackage(typeof(CountingExtension));
        int constructed = CountingExtension.Constructed;
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "Test.CountingExtension" };

        var first = ExtensionDiscovery.Discover([package], allowed);
        var second = ExtensionDiscovery.Discover([package], new HashSet<string> { "Test.Other" });
        var third = ExtensionDiscovery.Discover([]);
        var fourth = ExtensionDiscovery.Discover([package]);

        var original = Assert.Single(first.OfType<CountingExtension>());
        Assert.Empty(second.OfType<CountingExtension>());
        Assert.Empty(third.OfType<CountingExtension>());
        Assert.NotSame(original, Assert.Single(fourth.OfType<CountingExtension>()));
        Assert.Equal(2, CountingExtension.Constructed - constructed);
    }

    [Fact]
    public void Discovery_RejectsAnInvalidDeclarationAndContinuesWithTheNextOne()
    {
        using var scope = new RuntimeScope(_host);
        var package = EmitPackage(typeof(object), typeof(CountingExtension));
        var extensions = ExtensionDiscovery.Discover([package]);

        Assert.Contains("Invalid extension declaration for Test.Object", Assert.Single(Warnings));
        Assert.Single(extensions.OfType<CountingExtension>());
        Assert.Same(_recording, Assert.Single(extensions.OfType<RecordingExtension>()));
    }

    [Fact]
    public void UseSuperExtensions_TakesThisRunsFailureThreshold_AfterAnEarlierAttach()
    {
        // The earlier attach ran with defaults. Super Initialize applies the Robot's settings.
        Host.Settings = new DictionarySettingsReader(new Dictionary<string, object> { [SuperExtensionsSettingKeys.FailureThreshold] = 2 });
        var bad = new ThrowingExtension("Bad", FailAt.OnActivityStarted);
        SuperExtensions.Register(bad);
        var root = new Sequence { Activities = { new AttachOnce(), new SuperInitialize() } };
        for (int n = 0; n < 6; n++)
        {
            root.Activities.Add(Greeting($"Message {n}"));
        }
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root);
        invoker.Extensions.Add(_host);

        invoker.Invoke(TimeSpan.FromSeconds(30));

        Assert.Equal(2, bad.Calls);
    }

    [Fact]
    public void UseSuperExtensions_RobotWithoutSettingsReturnsToTheDefaultThreshold()
    {
        var hostSettings = new DictionarySettingsReader(new() { [SuperExtensionsSettingKeys.FailureThreshold] = 2 });
        Host.Settings = null;
        var bad = new ThrowingExtension("Bad", FailAt.OnActivityStarted);
        var root = new Sequence { Activities = { new CheckHostThreshold(), new SuperInitialize() } };
        for (int n = 0; n < 12; n++)
        {
            root.Activities.Add(Greeting($"Message {n}"));
        }
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, [bad], projectSettings: hostSettings);
        invoker.Extensions.Add(_host);

        invoker.Invoke(TimeSpan.FromSeconds(30));

        Assert.Equal(ExtensionFailureTracker.DefaultThreshold, bad.Calls);
    }

    private sealed class CheckHostThreshold : CodeActivity
    {
        protected override void Execute(CodeActivityContext context) =>
            Assert.Equal(2, SuperExtensions.DispatcherFor(context)!.Failures.Threshold);
    }

    [Fact]
    public void UseSuperExtensions_TakesThisRunsFailureThreshold()
    {
        // The dispatcher starts at the host default. The Robot asks for a threshold of two.
        Host.Settings = new DictionarySettingsReader(new Dictionary<string, object> { [SuperExtensionsSettingKeys.FailureThreshold] = 2 });
        var bad = new ThrowingExtension("Bad", FailAt.OnActivityStarted);
        SuperExtensions.Register(bad);
        var root = new Sequence { Activities = { new SuperInitialize() } };
        for (int n = 0; n < 6; n++)
        {
            root.Activities.Add(Greeting($"Message {n}"));
        }
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root);
        invoker.Extensions.Add(_host);

        invoker.Invoke(TimeSpan.FromSeconds(30));

        Assert.Equal(2, bad.Calls);
        Assert.Single(Warnings, w => w.Contains("'Bad' failed in") && w.Contains("2 times in a row") && w.Contains("disabled for the rest of this run"));
    }

    [Fact]
    public void Discovery_PreservesTheSelectionWhenHostRegistrationsChange()
    {
        var first = ExtensionDiscovery.Discover([]);
        SuperExtensions.Clear();
        var replacement = new CountingExtension();
        SuperExtensions.Register(replacement);
        var second = ExtensionDiscovery.Discover([]);

        Assert.Same(_recording, Assert.Single(first));
        Assert.Same(replacement, Assert.Single(second));
    }

    [Fact]
    public void SeparateRuns_EachAttach()
    {
        Run(new Sequence { Activities = { new SuperInitialize(), Greeting("First") } });
        Run(new Sequence { Activities = { new SuperInitialize(), Greeting("Second") } });

        Assert.Equal(1, Recorded("First", "Closed"));
        Assert.Equal(1, Recorded("Second", "Closed"));
        Assert.DoesNotContain(Verbose, m => m.Contains(Repeat));
    }

    [Fact]
    public void Registry_DoesNotKeepAFinishedWorkflowAlive()
    {
        var host = RunAndForgetHost();

        for (int n = 0; n < 5 && host.IsAlive; n++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        Assert.False(host.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference RunAndForgetHost()
    {
        var probe = new CaptureHost();
        Run(new Sequence { Activities = { new SuperInitialize(), probe } });
        return probe.Host!;
    }

    [Fact]
    public void Discovery_KeepsTheAlreadyRegisteredInstanceOfADeclaredType()
    {
        var package = EmitPackage(typeof(CountingExtension));
        var installed = Assert.Single(ExtensionDiscovery.Discover([package]).OfType<CountingExtension>());
        SuperExtensions.Register(installed);
        int constructed = CountingExtension.Constructed;

        var extensions = ExtensionDiscovery.Discover([package]);

        Assert.Equal(constructed, CountingExtension.Constructed);
        Assert.Same(installed, Assert.Single(extensions.OfType<CountingExtension>()));
        Assert.Same(_recording, Assert.Single(extensions.OfType<RecordingExtension>()));
    }

    [Fact]
    public void Discovery_DisposesTheDuplicateAndNamesBothPackagesAndTheWinnerOnce()
    {
        using var scope = new RuntimeScope(_host);
        var first = EmitPackage(typeof(CollidingDisposableExtension));
        var second = EmitPackage(typeof(CollidingDisposableExtension));
        int disposed = CollidingDisposableExtension.Disposed;

        var extensions = ExtensionDiscovery.Discover([first, second]);

        Assert.Equal(1, CollidingDisposableExtension.Disposed - disposed);
        Assert.Same(first, Assert.Single(extensions.OfType<CollidingDisposableExtension>()).GetType().Assembly);
        var warning = Assert.Single(Warnings);
        Assert.Contains("Colliding", warning);
        Assert.Contains(second.GetName().Name!, warning);
        Assert.Contains($"({first.GetName().Name}), which stays registered", warning);

        extensions.ReleaseOwned();
        extensions.ReleaseOwned();
        Assert.Equal(2, CollidingDisposableExtension.Disposed - disposed);
    }

    [Fact]
    public void Discovery_NeverDisposesHostOwnedExtensions()
    {
        var hostInstance = new CollidingDisposableExtension();
        var package = EmitPackage(typeof(CollidingDisposableExtension));
        int disposed = CollidingDisposableExtension.Disposed;

        var extensions = ExtensionDiscovery.Discover([package], supplied: [hostInstance]);
        Assert.Same(hostInstance, Assert.Single(extensions));
        Assert.Equal(1, CollidingDisposableExtension.Disposed - disposed);

        extensions.ReleaseOwned();
        Assert.Equal(1, CollidingDisposableExtension.Disposed - disposed);
    }

    [Fact]
    public void Discovery_ContainsAThrowingDispose_ButRethrowsAFatalOne()
    {
        using var scope = new RuntimeScope(_host);
        SuperExtensions.Register(new ThrowingExtension("Colliding", FailAt.None));
        var package = EmitPackage(typeof(CollidingDisposableExtension), typeof(CountingExtension));

        CollidingDisposableExtension.DisposeException = () => new InvalidOperationException("dispose failure");
        var extensions = ExtensionDiscovery.Discover([package]);
        var warning = Assert.Single(Warnings, w => w.Contains("failed to dispose extension"));
        Assert.Contains("InvalidOperationException", warning);
        Assert.DoesNotContain("dispose failure", warning);
        Assert.Single(Warnings, w => w.Contains("skipped extension"));
        Assert.Single(extensions.OfType<CountingExtension>());

        CollidingDisposableExtension.DisposeException = () => new OutOfMemoryException("test: out of memory");
        Assert.Throws<OutOfMemoryException>(() => ExtensionDiscovery.Discover([package]));
    }

    /// <summary>Stand in for a package with one assembly-level declaration per concrete extension.</summary>
    internal static Assembly EmitPackage(params Type[] bases)
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("Super.Extensions.Tests.Package" + Guid.NewGuid().ToString("N")),
            AssemblyBuilderAccess.RunAndCollect);
        var module = assembly.DefineDynamicModule("Package");
        var constructor = typeof(SuperExtensionAttribute).GetConstructor([typeof(Type)])!;
        Assembly package = assembly;
        foreach (var baseType in bases)
        {
            var builder = module.DefineType("Test." + baseType.Name, TypeAttributes.Public | TypeAttributes.Sealed, baseType);
            builder.DefineDefaultConstructor(MethodAttributes.Public);
            var extension = builder.CreateType()!;
            package = extension.Assembly; // RuntimeAssembly, distinct from its builder.

            // Emit the same local type name as compiled C#. CustomAttributeBuilder qualifies the
            // name and forces the runtime to resolve a dynamic assembly that has no file on disk.
            using var blob = new MemoryStream();
            using var writer = new BinaryWriter(blob);
            writer.Write((ushort)1); // custom attribute prolog
            writer.Write(extension.FullName!);
            writer.Write((ushort)0); // no named arguments
            assembly.SetCustomAttribute(constructor, blob.ToArray());
        }
        return package;
    }
}

/// <summary>Counts instances and Closed events for <see cref="Target"/>.</summary>
public class CountingExtension : IActivityExtension
{
    public const string Target = "Counted";
    private static int _constructed;
    private static int _closedEvents;

    public CountingExtension() => Interlocked.Increment(ref _constructed);

    public static int Constructed => Volatile.Read(ref _constructed);

    public static int ClosedEvents => Volatile.Read(ref _closedEvents);

    public string Name => "Counting";

    public Type DeclaringType => typeof(CountingExtension);

    public string XmlNamespace => "clr-namespace:Super.Extensions.Tests;assembly=Super.Extensions.Tests";

    public IReadOnlyList<ExtensionPropertyDefinition> Properties => Array.Empty<ExtensionPropertyDefinition>();

    public bool AppliesTo(Activity activity) => activity.DisplayName == Target;

    public void OnActivityStarted(ExtensionExecutionContext context) { }

    public void OnActivityClosed(ExtensionExecutionContext context) => Interlocked.Increment(ref _closedEvents);
}

/// <summary>Disposable extension named "Colliding" that applies to nothing.</summary>
public class CollidingDisposableExtension : IActivityExtension, IDisposable
{
    private static int _disposed;

    /// <summary>When set, Dispose throws this (on this thread only).</summary>
    [ThreadStatic]
    public static Func<Exception>? DisposeException;

    /// <summary>When set, the constructor and Dispose run this (on this thread only).</summary>
    [ThreadStatic]
    public static Action<string>? Callback;

    public CollidingDisposableExtension() => Callback?.Invoke("constructor");

    public static int Disposed => Volatile.Read(ref _disposed);

    public string Name => "Colliding";

    public Type DeclaringType => typeof(CollidingDisposableExtension);

    public string XmlNamespace => "clr-namespace:Super.Extensions.Tests;assembly=Super.Extensions.Tests";

    public IReadOnlyList<ExtensionPropertyDefinition> Properties => Array.Empty<ExtensionPropertyDefinition>();

    public bool AppliesTo(Activity activity) => false;

    public void OnActivityStarted(ExtensionExecutionContext context) { }

    public void OnActivityClosed(ExtensionExecutionContext context) { }

    public void Dispose()
    {
        Interlocked.Increment(ref _disposed);
        Callback?.Invoke("disposal");
        if (DisposeException is { } create)
        {
            throw create();
        }
    }
}

/// <summary>Records Closed and Executing events of <see cref="Beacon"/> activities from any thread.</summary>
public sealed class ConcurrentRecordingExtension : IActivityExtension
{
    public ConcurrentRecordingExtension(string name) => Name = name;

    public ConcurrentQueue<(Guid WorkflowInstanceId, string Name, string State)> Events { get; } = new();

    public string Name { get; }

    public Type DeclaringType => typeof(ConcurrentRecordingExtension);

    public string XmlNamespace => "clr-namespace:Super.Extensions.Tests;assembly=Super.Extensions.Tests";

    public IReadOnlyList<ExtensionPropertyDefinition> Properties => Array.Empty<ExtensionPropertyDefinition>();

    public bool AppliesTo(Activity activity) => activity is Beacon;

    public void OnActivityStarted(ExtensionExecutionContext context)
        => Events.Enqueue((context.WorkflowInstanceId, context.Activity.Name, context.State));

    public void OnActivityClosed(ExtensionExecutionContext context)
        => Events.Enqueue((context.WorkflowInstanceId, context.Activity.Name, context.State));
}

/// <summary>Does nothing; only <see cref="ConcurrentRecordingExtension"/> applies to it.</summary>
public sealed class Beacon : CodeActivity
{
    protected override void Execute(CodeActivityContext context) { }
}

/// <summary>Asks for argument values and applies to nothing.</summary>
public sealed class ArgumentHungryExtension : IActivityExtension
{
    public ArgumentHungryExtension(string name) => Name = name;

    public string Name { get; }

    public Type DeclaringType => typeof(ArgumentHungryExtension);

    public string XmlNamespace => "clr-namespace:Super.Extensions.Tests;assembly=Super.Extensions.Tests";

    public IReadOnlyList<ExtensionPropertyDefinition> Properties => Array.Empty<ExtensionPropertyDefinition>();

    public bool CapturesArguments => true;

    public bool AppliesTo(Activity activity) => false;

    public void OnActivityStarted(ExtensionExecutionContext context) { }

    public void OnActivityClosed(ExtensionExecutionContext context) { }
}

/// <summary>Loads a package that declares an extension between two calls to Super Initialize.</summary>
public sealed class LoadLateExtensionAssembly : CodeActivity
{
    public Assembly? Package { get; private set; }

    protected override void Execute(CodeActivityContext context)
        => Package = IdempotentAttachTests.EmitPackage(typeof(CountingExtension));
}

/// <summary>Runs a workflow as its own CoreWF instance, passing this run's Robot runtime on.</summary>
public sealed class InvokeNested : CodeActivity
{
    public Activity? Child { get; set; }

    protected override void Execute(CodeActivityContext context)
    {
        var invoker = new WorkflowInvoker(Child!);
        if (context.GetExtension<IExecutorRuntime>() is { } runtime)
        {
            invoker.Extensions.Add(runtime);
        }
        invoker.Invoke(TimeSpan.FromSeconds(30));
    }
}

/// <summary>Waits until every workflow sharing the barrier has reached it.</summary>
public sealed class WaitForAll : CodeActivity
{
    public Barrier? Barrier { get; set; }

    protected override void Execute(CodeActivityContext context)
    {
        if (!Barrier!.SignalAndWait(TimeSpan.FromSeconds(10)))
        {
            throw new TimeoutException("the other workflows never reached the barrier");
        }
    }
}

/// <summary>Calls the public attach API once, without argument capture.</summary>
public sealed class AttachOnce : CodeActivity
{
    protected override void Execute(CodeActivityContext context) => SuperExtensions.AttachToCurrentWorkflow(context);
}

/// <summary>Calls the public attach API twice from inside the running workflow.</summary>
public sealed class AttachTwice : CodeActivity
{
    protected override void Execute(CodeActivityContext context)
    {
        SuperExtensions.AttachToCurrentWorkflow(context);
        SuperExtensions.AttachToCurrentWorkflow(context);
    }
}

/// <summary>Puts the real member resolver back, so a later Super Initialize in the same run can attach.</summary>
public sealed class RestoreResolver : CodeActivity
{
    protected override void Execute(CodeActivityContext context) => LiveExecutionHook.Resolver = ReflectionHookMemberResolver.Instance;
}

/// <summary>Captures a weak reference to the running workflow's CoreWF host.</summary>
public sealed class CaptureHost : CodeActivity
{
    public WeakReference? Host { get; private set; }

    protected override void Execute(CodeActivityContext context) => Host = new WeakReference(LiveExecutionHook.GetHost(context));
}
