using System.Activities;
using System.Activities.Expressions;
using System.Activities.Statements;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Super.Activities;
using UiPath.Robot.Activities.Api;
using Xunit;
using TraceEventType = System.Diagnostics.TraceEventType;

namespace Super.Extensions.Tests;

/// <summary>
/// Super Initialize runs again in REFramework's Init state, in loops and in invoked entry points. A
/// workflow must still get one dispatcher, so no event is repeated, and discovery must not create (and
/// leak) extension instances that are already registered.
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
        SuperRuntime.ProjectSettings = null;
        SuperRuntime.AttachStatus = null;
    }

    public void Dispose()
    {
        LiveExecutionHook.Resolver = ReflectionHookMemberResolver.Instance;
        ExtensionDiscovery.GetTypes = assembly => assembly.GetTypes();
        CollidingDisposableExtension.DisposeException = null;
        SuperExtensions.Clear();
        SuperRuntime.Host = null;
        SuperRuntime.ProjectSettings = null;
        SuperRuntime.AttachStatus = null;
    }

    private RecordingExecutorRuntime Host => (RecordingExecutorRuntime)(object)_host;

    private List<string> Verbose => Host.Entries.Where(e => e.Level == TraceEventType.Verbose).Select(e => e.Message).ToList();

    /// <summary>Warnings, minus the one discovery logs for a test double whose constructor throws.</summary>
    private List<string> Warnings => Host.Entries
        .Where(e => e.Level == TraceEventType.Warning && !e.Message.Contains("failed to create extension"))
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
        Assert.Equal(SuperAttachState.Attached, SuperRuntime.AttachStatus!.State);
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

        // 100 iterations with one dispatcher give 100 events, not 1 + 2 + ... + 100.
        Assert.Equal(100, Recorded("Iteration", "Closed"));
        Assert.Equal(1, CountingExtension.Constructed - constructed);

        // Discovery ran once: it reports the test double whose constructor always throws on every run.
        Assert.Single(Host.Messages, m => m.Contains("failed to create extension") && m.Contains(nameof(ThrowingConstructorExtension)));
        Assert.Single(SuperExtensions.All.OfType<CountingExtension>());
        Assert.Single(Verbose, m => m.Contains(Repeat));
        Assert.Empty(Warnings);
    }

    [Fact]
    public void UseSuperExtensions_WithSuperInitialize_DeliversEachEventOnce_AndStillDiscovers()
    {
        var root = new Sequence { Activities = { new SuperInitialize(), new SuperInitialize(), Greeting("Greet") } };
        int constructed = CountingExtension.Constructed;
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root);
        invoker.Extensions.Add(_host);

        invoker.Invoke(TimeSpan.FromSeconds(30));

        Assert.Equal(1, Recorded("Greet", "Executing"));
        Assert.Equal(1, Recorded("Greet", "Closed"));

        // Super Initialize still registers the installed extensions for the host's dispatcher, once.
        Assert.Equal(1, CountingExtension.Constructed - constructed);
        Assert.Single(Verbose, m => m.Contains("UseSuperExtensions"));
        Assert.Single(Verbose, m => m.Contains(Repeat));
        Assert.Equal(SuperAttachState.Attached, SuperRuntime.AttachStatus!.State);
        Assert.Empty(Warnings);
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
        var bad = new ThrowingExtension("AlwaysThrows", FailAt.OnBeforeExecute);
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

        Run(new Sequence { Activities = { new SuperInitialize(), new RestoreResolver(), new SuperInitialize(), Greeting("Greet") } });

        Assert.Equal(1, Recorded("Greet", "Closed"));
        Assert.Equal(SuperAttachState.Attached, SuperRuntime.AttachStatus!.State);
        Assert.Single(Warnings, w => w.Contains("could not attach to this workflow"));
        Assert.DoesNotContain(Verbose, m => m.Contains(Repeat));
    }

    [Fact]
    public void HookThatCannotReachTheWorkflow_StillRegistersTheInstalledExtensions()
    {
        // Activities such as Track Event use the registered extension directly, without the dispatcher.
        LiveExecutionHook.Resolver = new FaultyResolver(missing: "_host");

        Run(new Sequence { Activities = { new SuperInitialize(), Greeting("Greet") } });

        Assert.Equal(SuperAttachState.Failed, SuperRuntime.AttachStatus!.State);
        Assert.Equal("ActivityExecutor._host", SuperRuntime.AttachStatus.Member);
        Assert.Single(SuperExtensions.All.OfType<CountingExtension>());
        Assert.Empty(_recording.Events);
    }

    [Fact]
    public void ConcurrentDiscovery_CreatesEachTypeOnce()
    {
        const int threads = 8;
        int constructed = CountingExtension.Constructed;
        using var start = new Barrier(threads);
        var failures = new ConcurrentQueue<Exception>();
        var workers = Enumerable.Range(0, threads).Select(_ => new Thread(() =>
        {
            try
            {
                start.SignalAndWait();
                ExtensionDiscovery.RegisterDiscovered();
            }
            catch (Exception ex)
            {
                failures.Enqueue(ex);
            }
        })).ToList();

        workers.ForEach(t => t.Start());
        workers.ForEach(t => t.Join());

        Assert.Empty(failures);
        Assert.Equal(1, CountingExtension.Constructed - constructed);
        Assert.Single(SuperExtensions.All.OfType<CountingExtension>());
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
    public void AttachToCurrentWorkflow_ThenSuperInitialize_StillRegistersTheInstalledExtensions()
    {
        int closed = CountingExtension.ClosedEvents;

        Run(new Sequence { Activities = { new AttachOnce(), new SuperInitialize(), new Beacon { DisplayName = CountingExtension.Target } } });

        Assert.Single(SuperExtensions.All.OfType<CountingExtension>());
        Assert.Equal(1, CountingExtension.ClosedEvents - closed);
        Assert.Single(Verbose, m => m.Contains(Repeat));
    }

    [Fact]
    public void RepeatedSuperInitialize_RegistersExtensionsWhosePackageLoadedSince()
    {
        // The package's assembly loads between the two Super Initialize, as when only an invoked workflow uses it.
        var load = new LoadLateExtensionAssembly();

        Run(new Sequence { Activities = { new SuperInitialize(), load, new SuperInitialize(), Greeting(LateExtensionBase.Target), Greeting("Greet") } });

        var late = Assert.Single(SuperExtensions.All.OfType<LateExtensionBase>(), e => e.GetType() == load.Type);
        Assert.Equal(new[] { "Executing", "Closed" }, late.States);
        Assert.Equal(1, Recorded("Greet", "Closed")); // still one dispatcher
    }

    [Fact]
    public void UseSuperExtensionsWithoutCapture_WarnsOnce_WhenAnExtensionAsksForArguments()
    {
        SuperExtensions.Register(new ArgumentHungryExtension("Hungry"));
        var root = new Sequence { Activities = { new SuperInitialize(), new SuperInitialize(), Greeting("Greet") } };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root);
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
        SuperExtensions.Register(new ArgumentHungryExtension("Hungry"));
        var root = new Sequence { Activities = { new SuperInitialize(), Greeting("Greet") } };
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root, captureArguments: true);
        invoker.Extensions.Add(_host);

        invoker.Invoke(TimeSpan.FromSeconds(30));

        Assert.Empty(Warnings);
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
    public void Discovery_DoesNotDisposeAnExtensionThatRegisteredItself()
    {
        SuperRuntime.Host = _host;

        ExtensionDiscovery.RegisterDiscovered();

        var self = Assert.Single(SuperExtensions.All.OfType<SelfRegisteringExtension>());
        Assert.False(self.IsDisposed);
        Assert.DoesNotContain(Warnings, w => w.Contains(nameof(SelfRegisteringExtension)));
    }

    [Fact]
    public void Discovery_WaitsForADiscoveryAlreadyRunning()
    {
        // A workflow that starts discovery while another is still scanning waits for it rather than racing it.
        SuperRuntime.Host = _host;
        var slow = LateExtensionBase.Emit("Slow")[0];
        using var scanning = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        ExtensionDiscovery.GetTypes = assembly =>
        {
            if (assembly == slow.Assembly)
            {
                scanning.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            }
            return assembly.GetTypes();
        };

        var first = Task.Run(ExtensionDiscovery.RegisterDiscovered);
        Assert.True(scanning.Wait(TimeSpan.FromSeconds(10)));
        var second = Task.Run(ExtensionDiscovery.RegisterDiscovered);
        bool secondDidNotWait = second.Wait(TimeSpan.FromMilliseconds(250));
        release.Set();

        Assert.True(Task.WaitAll(new[] { first, second }, TimeSpan.FromSeconds(10)));
        Assert.False(secondDidNotWait);
        Assert.Single(SuperExtensions.All, e => e.GetType() == slow);
    }

    [Fact]
    public void Discovery_AfterAFatalFailure_ScansTheAssembliesItHadNotReachedNextTime()
    {
        SuperRuntime.Host = _host;
        var failing = LateExtensionBase.Emit("Failing")[0];
        var after = LateExtensionBase.Emit("After")[0]; // loaded later, so reached after the failing one
        ExtensionDiscovery.GetTypes = assembly => assembly == failing.Assembly
            ? throw new OutOfMemoryException("test: out of memory")
            : assembly.GetTypes();
        Assert.Throws<OutOfMemoryException>(() => ExtensionDiscovery.RegisterDiscovered());
        Assert.DoesNotContain(SuperExtensions.All, e => e.GetType() == after);

        // The next call, in the same registry generation, still reaches the assembly after it.
        ExtensionDiscovery.GetTypes = assembly => assembly.GetTypes();
        ExtensionDiscovery.RegisterDiscovered();
        Assert.Single(SuperExtensions.All, e => e.GetType() == after);
    }

    [Fact]
    public void Discovery_DoesNotCreateATypeThatAnotherExtensionRegisteredDuringThePass()
    {
        // The first extension's constructor creates the second, which registers itself. Creating the second
        // again would throw on its duplicate registration and lose whatever it had allocated.
        SuperRuntime.Host = _host;
        var types = LateExtensionBase.EmitTypes(("Outer", typeof(CreatesPartnerBase)), ("Inner", typeof(RegistersItselfBase)));
        var (outer, inner) = (types[0], types[1]);
        CreatesPartnerBase.Partners[outer] = inner;
        ExtensionDiscovery.GetTypes = assembly => assembly == outer.Assembly ? new Type?[] { outer, inner } : assembly.GetTypes();
        try
        {
            ExtensionDiscovery.RegisterDiscovered();
        }
        finally
        {
            CreatesPartnerBase.Partners.TryRemove(outer, out _);
        }

        Assert.Equal(1, RegistersItselfBase.Constructed[inner]);
        Assert.Single(SuperExtensions.All, e => e.GetType() == outer);
        Assert.Single(SuperExtensions.All, e => e.GetType() == inner);
        Assert.DoesNotContain(Host.Messages, m => m.Contains($"failed to create extension {inner.FullName}:"));
    }

    [Fact]
    public void Discovery_AfterTheRegistryIsCleared_LoadsTypesThatWereMissingADependency()
    {
        // A package whose dependency is missing: GetTypes returns only some of its types.
        SuperRuntime.Host = _host;
        var types = LateExtensionBase.Emit("Loaded", "NeedsDependency");
        var (loaded, needsDependency) = (types[0], types[1]);
        int calls = 0;
        ExtensionDiscovery.GetTypes = assembly =>
        {
            if (assembly != loaded.Assembly)
            {
                return assembly.GetTypes();
            }
            calls++;
            // Shaped as the runtime throws it: null for each type that failed to load, with its exception.
            return calls == 1
                ? throw new ReflectionTypeLoadException(new Type?[] { loaded, null }, new Exception?[] { null, new FileNotFoundException("missing dependency") })
                : assembly.GetTypes();
        };

        ExtensionDiscovery.RegisterDiscovered();
        Assert.Single(SuperExtensions.All, e => e.GetType() == loaded);
        Assert.DoesNotContain(SuperExtensions.All, e => e.GetType() == needsDependency);

        // An extension package, as some of its types that did load are extensions: a warning.
        string partial = $"could not load all types of {loaded.Assembly.GetName().Name} (System.IO.FileNotFoundException: missing dependency), so extensions among them are not registered.";
        Assert.Single(Warnings, w => w.Contains(partial));

        // A repeat in the same registry generation doesn't scan the assembly again (a loop stays cheap)...
        ExtensionDiscovery.RegisterDiscovered();
        Assert.Equal(1, calls);

        // ...and once the registry is cleared, its types are loaded again rather than taken from a partial cache.
        SuperExtensions.Clear();
        ExtensionDiscovery.RegisterDiscovered();
        Assert.Equal(2, calls);
        Assert.Single(SuperExtensions.All, e => e.GetType() == needsDependency);
        Assert.Single(SuperExtensions.All, e => e.GetType() == loaded);

        // Now complete, the list is cached: another Clear doesn't load the types a third time.
        SuperExtensions.Clear();
        ExtensionDiscovery.RegisterDiscovered();
        Assert.Equal(2, calls);
        Assert.Single(Warnings, w => w.Contains(partial));
    }

    [Fact]
    public void Discovery_ContainsAnAssemblyItCannotRead_ButRethrowsAFatalFailure()
    {
        SuperRuntime.Host = _host;
        var unreadable = LateExtensionBase.Emit("Unreadable")[0];
        var after = LateExtensionBase.Emit("After")[0]; // loaded later, so scanned after the unreadable one
        ExtensionDiscovery.GetTypes = assembly => assembly == unreadable.Assembly
            ? throw new NotSupportedException("test: unreadable")
            : assembly.GetTypes();

        ExtensionDiscovery.RegisterDiscovered();

        // Discovery goes on past it, and says what it skipped: verbosely, as nothing marks it as an extension package.
        Assert.Single(SuperExtensions.All.OfType<CountingExtension>());
        Assert.Single(SuperExtensions.All, e => e.GetType() == after);
        Assert.DoesNotContain(SuperExtensions.All, e => e.GetType() == unreadable);
        string skipped = $"could not load all types of {unreadable.Assembly.GetName().Name} (System.NotSupportedException: test: unreadable)";
        Assert.Single(Verbose, m => m.Contains(skipped));
        Assert.DoesNotContain(Warnings, w => w.Contains(skipped));

        SuperExtensions.Clear();
        ExtensionDiscovery.GetTypes = assembly => assembly == unreadable.Assembly
            ? throw new OutOfMemoryException("test: out of memory")
            : assembly.GetTypes();
        Assert.Throws<OutOfMemoryException>(() => ExtensionDiscovery.RegisterDiscovered());
    }

    [Fact]
    public void Discovery_FindsTheParameterlessConstructor_WhenAnOverloadNeedsAMissingAssembly()
    {
        // Type.GetConstructor reads every constructor's signature, so one overload taking a type from a missing
        // assembly made discovery throw: Super Initialize failed and the assemblies after it were skipped.
        SuperRuntime.Host = _host;
        var types = LateExtensionBase.Emit("WithOverload", "Uninspectable");
        var (withOverload, uninspectable) = (types[0], types[1]);
        var after = LateExtensionBase.Emit("After")[0];
        int calls = 0;
        ExtensionDiscovery.GetTypes = assembly =>
        {
            if (assembly != withOverload.Assembly)
            {
                return assembly.GetTypes();
            }
            calls++;
            return new Type?[] { new NeedsMissingAssembly(withOverload, overloadOnly: true), new NeedsMissingAssembly(uninspectable, overloadOnly: false) };
        };

        ExtensionDiscovery.RegisterDiscovered();

        Assert.Single(SuperExtensions.All, e => e.GetType() == withOverload);
        Assert.DoesNotContain(SuperExtensions.All, e => e.GetType() == uninspectable);
        Assert.Single(SuperExtensions.All, e => e.GetType() == after);
        Assert.Single(Warnings, w => w.Contains($"could not load all types of {withOverload.Assembly.GetName().Name} (System.IO.FileNotFoundException:"));

        // The type that couldn't be inspected is looked at again once the registry is cleared.
        SuperExtensions.Clear();
        ExtensionDiscovery.RegisterDiscovered();
        Assert.Equal(2, calls);
    }

    [Fact]
    public void UseSuperExtensions_TakesThisRunsFailureThreshold_AfterAnEarlierAttach()
    {
        // AttachToCurrentWorkflow had only the process-wide settings; the Super Initialize after it applies the run's.
        Host.Settings = new DictionarySettingsReader(new Dictionary<string, object> { [SuperExtensionsSettingKeys.FailureThreshold] = 2 });
        var bad = new ThrowingExtension("Bad", FailAt.OnBeforeExecute);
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
    public void UseSuperExtensions_RunWithoutSettings_UsesTheDefaultThreshold_NotAnEarlierRunsSettings()
    {
        // An earlier run left its settings (threshold 2) process-wide, where the host's dispatcher read them; this
        // run has none, so from Super Initialize on the default applies, as for a dispatcher Super attaches.
        SuperRuntime.ProjectSettings = new DictionarySettingsReader(new Dictionary<string, object> { [SuperExtensionsSettingKeys.FailureThreshold] = 2 });
        Host.Settings = null;
        var bad = new ThrowingExtension("Bad", FailAt.OnBeforeExecute);
        SuperExtensions.Register(bad);
        var root = new Sequence { Activities = { new SuperInitialize() } };
        for (int n = 0; n < 12; n++)
        {
            root.Activities.Add(Greeting($"Message {n}"));
        }
        var invoker = new WorkflowInvoker(root).UseSuperExtensions(root);
        invoker.Extensions.Add(_host);

        invoker.Invoke(TimeSpan.FromSeconds(30));

        Assert.Equal(ExtensionFailureTracker.DefaultThreshold, bad.Calls);
    }

    [Fact]
    public void UseSuperExtensions_TakesThisRunsFailureThreshold()
    {
        // The host builds its dispatcher before the run's settings are known; the process-wide settings say
        // nothing (default 10), this run's say 2.
        Host.Settings = new DictionarySettingsReader(new Dictionary<string, object> { [SuperExtensionsSettingKeys.FailureThreshold] = 2 });
        var bad = new ThrowingExtension("Bad", FailAt.OnBeforeExecute);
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
    public void Discovery_AfterTheRegistryIsCleared_RegistersAgain()
    {
        int constructed = CountingExtension.Constructed;

        ExtensionDiscovery.RegisterDiscovered();
        SuperExtensions.Clear();
        ExtensionDiscovery.RegisterDiscovered();

        Assert.Equal(2, CountingExtension.Constructed - constructed);
        Assert.Single(SuperExtensions.All.OfType<CountingExtension>());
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
    public void Discovery_DoesNotCreateATypeThatIsAlreadyRegistered()
    {
        SuperExtensions.Register(new CountingExtension());
        int constructed = CountingExtension.Constructed;

        ExtensionDiscovery.RegisterDiscovered();
        ExtensionDiscovery.RegisterDiscovered();

        Assert.Equal(constructed, CountingExtension.Constructed);
        Assert.Single(SuperExtensions.All.OfType<CountingExtension>());
        Assert.Single(SuperExtensions.All.OfType<RecordingExtension>());
    }

    [Fact]
    public void Discovery_DisposesAnExtensionItCannotRegister()
    {
        SuperRuntime.Host = _host;
        SuperExtensions.Register(new ThrowingExtension("Colliding", FailAt.None));
        int disposed = CollidingDisposableExtension.Disposed;

        ExtensionDiscovery.RegisterDiscovered();

        Assert.Equal(1, CollidingDisposableExtension.Disposed - disposed);
        Assert.Empty(SuperExtensions.All.OfType<CollidingDisposableExtension>());

        // A real conflict: the losing extension never runs, so say which one won.
        var warning = Assert.Single(Warnings);
        Assert.Contains($"skipped extension {typeof(CollidingDisposableExtension).FullName} (Super.Extensions.Tests)", warning);
        Assert.Contains($"'Colliding' is already used by {typeof(ThrowingExtension).FullName} (Super.Extensions.Tests), which stays registered", warning);
    }

    [Fact]
    public void Discovery_ContainsAThrowingDispose_ButRethrowsAFatalOne()
    {
        SuperRuntime.Host = _host;
        SuperExtensions.Register(new ThrowingExtension("Colliding", FailAt.None));

        CollidingDisposableExtension.DisposeException = () => new InvalidOperationException("dispose failure");
        ExtensionDiscovery.RegisterDiscovered();
        Assert.Single(Warnings, w => w.Contains("failed to dispose extension") && w.Contains("InvalidOperationException: dispose failure"));
        Assert.Single(Warnings, w => w.Contains("skipped extension"));
        Assert.Single(SuperExtensions.All.OfType<CountingExtension>()); // the rest of discovery went on

        SuperExtensions.Clear();
        SuperExtensions.Register(new ThrowingExtension("Colliding", FailAt.None));
        CollidingDisposableExtension.DisposeException = () => new OutOfMemoryException("test: out of memory");
        Assert.Throws<OutOfMemoryException>(ExtensionDiscovery.RegisterDiscovered);
    }
}

/// <summary>Discoverable extension that counts its instances, and its Closed events on <see cref="Target"/>.</summary>
public sealed class CountingExtension : IActivityExtension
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

    public void OnBeforeExecute(ExtensionExecutionContext context) { }

    public void OnAfterExecute(ExtensionExecutionContext context) => Interlocked.Increment(ref _closedEvents);
}

/// <summary>Discoverable, disposable extension named "Colliding"; applies to nothing.</summary>
public sealed class CollidingDisposableExtension : IActivityExtension, IDisposable
{
    private static int _disposed;

    /// <summary>When set, Dispose throws this (on this thread only).</summary>
    [ThreadStatic]
    public static Func<Exception>? DisposeException;

    public static int Disposed => Volatile.Read(ref _disposed);

    public string Name => "Colliding";

    public Type DeclaringType => typeof(CollidingDisposableExtension);

    public string XmlNamespace => "clr-namespace:Super.Extensions.Tests;assembly=Super.Extensions.Tests";

    public IReadOnlyList<ExtensionPropertyDefinition> Properties => Array.Empty<ExtensionPropertyDefinition>();

    public bool AppliesTo(Activity activity) => false;

    public void OnBeforeExecute(ExtensionExecutionContext context) { }

    public void OnAfterExecute(ExtensionExecutionContext context) { }

    public void Dispose()
    {
        Interlocked.Increment(ref _disposed);
        if (DisposeException is { } create)
        {
            throw create();
        }
    }
}

/// <summary>
/// Records Closed and Executing events of <see cref="Beacon"/> activities from any thread. It has no
/// parameterless constructor, so discovery never picks it up.
/// </summary>
public sealed class ConcurrentRecordingExtension : IActivityExtension
{
    public ConcurrentRecordingExtension(string name) => Name = name;

    public ConcurrentQueue<(Guid WorkflowInstanceId, string Name, string State)> Events { get; } = new();

    public string Name { get; }

    public Type DeclaringType => typeof(ConcurrentRecordingExtension);

    public string XmlNamespace => "clr-namespace:Super.Extensions.Tests;assembly=Super.Extensions.Tests";

    public IReadOnlyList<ExtensionPropertyDefinition> Properties => Array.Empty<ExtensionPropertyDefinition>();

    public bool AppliesTo(Activity activity) => activity is Beacon;

    public void OnBeforeExecute(ExtensionExecutionContext context)
        => Events.Enqueue((context.WorkflowInstanceId, context.Activity.Name, context.State));

    public void OnAfterExecute(ExtensionExecutionContext context)
        => Events.Enqueue((context.WorkflowInstanceId, context.Activity.Name, context.State));
}

/// <summary>Does nothing; only <see cref="ConcurrentRecordingExtension"/> applies to it.</summary>
public sealed class Beacon : CodeActivity
{
    protected override void Execute(CodeActivityContext context) { }
}

/// <summary>Discoverable extension whose constructor registers it, as some packages do.</summary>
public sealed class SelfRegisteringExtension : IActivityExtension, IDisposable
{
    public SelfRegisteringExtension() => SuperExtensions.Register(this);

    public bool IsDisposed { get; private set; }

    public string Name => "SelfRegistering";

    public Type DeclaringType => typeof(SelfRegisteringExtension);

    public string XmlNamespace => "clr-namespace:Super.Extensions.Tests;assembly=Super.Extensions.Tests";

    public IReadOnlyList<ExtensionPropertyDefinition> Properties => Array.Empty<ExtensionPropertyDefinition>();

    public bool AppliesTo(Activity activity) => false;

    public void OnBeforeExecute(ExtensionExecutionContext context) { }

    public void OnAfterExecute(ExtensionExecutionContext context) { }

    public void Dispose() => IsDisposed = true;
}

/// <summary>Asks for argument values; applies to nothing. No parameterless constructor, so never discovered.</summary>
public sealed class ArgumentHungryExtension : IActivityExtension
{
    public ArgumentHungryExtension(string name) => Name = name;

    public string Name { get; }

    public Type DeclaringType => typeof(ArgumentHungryExtension);

    public string XmlNamespace => "clr-namespace:Super.Extensions.Tests;assembly=Super.Extensions.Tests";

    public IReadOnlyList<ExtensionPropertyDefinition> Properties => Array.Empty<ExtensionPropertyDefinition>();

    public bool CapturesArguments => true;

    public bool AppliesTo(Activity activity) => false;

    public void OnBeforeExecute(ExtensionExecutionContext context) { }

    public void OnAfterExecute(ExtensionExecutionContext context) { }
}

/// <summary>
/// Base for an extension type emitted at run time into a new assembly, standing in for a package whose
/// assembly loads in the middle of a run. Abstract, so discovery never creates it directly.
/// </summary>
public abstract class LateExtensionBase : IActivityExtension
{
    public const string Target = "Late target";

    /// <summary>Emits a new assembly with one concrete extension type per name.</summary>
    public static Type[] Emit(params string[] typeNames)
        => EmitTypes(typeNames.Select(name => (name, typeof(LateExtensionBase))).ToArray());

    /// <summary>Emits a new assembly with one concrete type per name, each deriving from its given base.</summary>
    public static Type[] EmitTypes(params (string Name, Type Base)[] types)
    {
        var assembly = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("Super.Extensions.Tests.Late" + Guid.NewGuid().ToString("N")),
            System.Reflection.Emit.AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("Late");
        return types.Select(t =>
        {
            var type = module.DefineType(t.Name, TypeAttributes.Public | TypeAttributes.Sealed, t.Base);
            type.DefineDefaultConstructor(MethodAttributes.Public);
            return type.CreateType()!;
        }).ToArray();
    }

    public List<string> States { get; } = new();

    /// <summary>Unique per emitted type, so emitted types never collide with each other.</summary>
    public string Name => $"Late {GetType().Assembly.GetName().Name}.{GetType().Name}";

    public Type DeclaringType => GetType();

    public string XmlNamespace => "clr-namespace:Super.Extensions.Tests;assembly=Super.Extensions.Tests";

    public IReadOnlyList<ExtensionPropertyDefinition> Properties => Array.Empty<ExtensionPropertyDefinition>();

    public bool AppliesTo(Activity activity) => activity.DisplayName == Target;

    public void OnBeforeExecute(ExtensionExecutionContext context) => States.Add(context.State);

    public void OnAfterExecute(ExtensionExecutionContext context) => States.Add(context.State);
}

/// <summary>Base for an emitted extension whose constructor creates its partner extension, if it has one.</summary>
public abstract class CreatesPartnerBase : LateExtensionBase
{
    public static readonly ConcurrentDictionary<Type, Type> Partners = new();

    protected CreatesPartnerBase()
    {
        if (Partners.TryGetValue(GetType(), out var partner))
        {
            Activator.CreateInstance(partner);
        }
    }
}

/// <summary>Base for an emitted extension whose constructor registers it; counts instances per type.</summary>
public abstract class RegistersItselfBase : LateExtensionBase
{
    public static readonly ConcurrentDictionary<Type, int> Constructed = new();

    protected RegistersItselfBase()
    {
        Constructed.AddOrUpdate(GetType(), 1, (_, count) => count + 1);
        SuperExtensions.Register(this);
    }
}

/// <summary>
/// Stands in for a loaded extension type whose constructors take a type from an assembly that can't be loaded:
/// reading such a constructor's signature throws, as it does at run time. With <c>overloadOnly</c>, only a
/// second overload does, and the parameterless constructor is fine.
/// </summary>
public sealed class NeedsMissingAssembly : TypeDelegator
{
    private readonly bool _overloadOnly;

    public NeedsMissingAssembly(Type type, bool overloadOnly)
        : base(type) => _overloadOnly = overloadOnly;

    public override ConstructorInfo[] GetConstructors(BindingFlags bindingAttr)
        => _overloadOnly
            ? base.GetConstructors(bindingAttr).Prepend(new OverloadTakingAMissingType(this)).ToArray()
            : throw MissingAssemblyError();

    // Type.GetConstructor(Type[]) reads every constructor's signature, so it fails either way.
    protected override ConstructorInfo? GetConstructorImpl(BindingFlags bindingAttr, Binder? binder, CallingConventions callConvention, Type[] types, ParameterModifier[]? modifiers)
        => throw MissingAssemblyError();

    private static FileNotFoundException MissingAssemblyError()
        => new("Could not load file or assembly 'Missing.Dependency, Version=1.0.0.0'. The system cannot find the file specified.", "Missing.Dependency");

    private sealed class OverloadTakingAMissingType : ConstructorInfo
    {
        private readonly Type _declaringType;

        public OverloadTakingAMissingType(Type declaringType) => _declaringType = declaringType;

        public override MethodAttributes Attributes => MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;

        public override RuntimeMethodHandle MethodHandle => throw new NotSupportedException();

        public override Type DeclaringType => _declaringType;

        public override string Name => ConstructorName;

        public override Type ReflectedType => _declaringType;

        public override object[] GetCustomAttributes(bool inherit) => Array.Empty<object>();

        public override object[] GetCustomAttributes(Type attributeType, bool inherit) => Array.Empty<object>();

        public override bool IsDefined(Type attributeType, bool inherit) => false;

        public override MethodImplAttributes GetMethodImplementationFlags() => MethodImplAttributes.IL;

        public override ParameterInfo[] GetParameters() => throw MissingAssemblyError();

        public override object Invoke(BindingFlags invokeAttr, Binder? binder, object?[]? parameters, System.Globalization.CultureInfo? culture)
            => throw new NotSupportedException();

        public override object? Invoke(object? obj, BindingFlags invokeAttr, Binder? binder, object?[]? parameters, System.Globalization.CultureInfo? culture)
            => throw new NotSupportedException();
    }
}

/// <summary>Emits a new assembly with a concrete <see cref="LateExtensionBase"/>, as a package loading mid-run would.</summary>
public sealed class LoadLateExtensionAssembly : CodeActivity
{
    public Type? Type { get; private set; }

    protected override void Execute(CodeActivityContext context) => Type = LateExtensionBase.Emit("LateExtension")[0];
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
