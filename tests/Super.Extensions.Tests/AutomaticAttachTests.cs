using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using Super.TestFixtures;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using Xunit;

[assembly: Super.Extensions.SuperExtension(typeof(Super.Extensions.Tests.AutomaticAttachTests.Listener))]

namespace Super.Extensions.Tests;

/// <summary>Workflows that contain a Super activity but no Super Initialize.</summary>
public sealed class AutomaticAttachTests : IDisposable
{
    private const string Trace = "0af7651916cd43dd8448eb211c80319c", Span = "b7ad6b7169203331";
    private const string Parent = $"00-{Trace}-{Span}-01";
    private const string Setting = "SUPER_EXTENSIONS_AUTOMATIC_ATTACH";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private readonly DirectoryInfo _project = Directory.CreateTempSubdirectory();
    private readonly Dictionary<string, object> _settings = new()
    {
        [SuperExtensionsSettingKeys.AllowedExtensionTypes] = typeof(Listener).FullName!
    };
    private readonly RecordingExecutorRuntime _robot;
    private RunContext? _run;
    private Listener? _listener;

    public AutomaticAttachTests()
    {
        File.WriteAllText(Path.Combine(_project.FullName, "project.json"),
            """{"dependencies":{"Super.Extensions.Tests":"[1.0.0]"}}""");
        _robot = (RecordingExecutorRuntime)DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        _robot.JobInformation = FakeJobInformation.Create(_project.FullName);
        _robot.Settings = new DictionarySettingsReader(_settings);
    }

    public void Dispose()
    {
        _project.Delete(recursive: true);
        Environment.SetEnvironmentVariable("SUPER_DISABLED", null);
        Environment.SetEnvironmentVariable("TRACEPARENT", null);
        Environment.SetEnvironmentVariable(Setting, null);
    }

    private IEnumerable<string> Warnings =>
        _robot.Entries.Where(static e => e.Level <= System.Diagnostics.TraceEventType.Warning).Select(static e => e.Message);

    [Theory]
    // By default the caller decides, with a context in the declared argument.
    [InlineData(null, Parent, "in_TraceParent", true)]
    [InlineData("linked", Parent, "IN_TRACEPARENT", true)]
    [InlineData("Linked", null, "in_TraceParent", false)]
    [InlineData("Linked", Parent, "in_Other", false)]
    [InlineData("Always", null, null, true)]
    [InlineData("Always", Parent, "in_TraceParent", true)]
    [InlineData("Never", Parent, "in_TraceParent", false)]
    public void AttachesOnlyWhenTheCallerOrTheSettingAsks(string? setting, string? value, string? argument, bool attached)
    {
        if (setting != null) _settings[SuperExtensionsSettingKeys.AutomaticAttach] = setting;
        Invoke(Child(argument), argument, value);

        Assert.True(attached == (_listener != null), string.Join("|", _robot.Messages));
        if (!attached)
        {
            Assert.DoesNotContain(_robot.Messages, m => m.Contains("binding="));
            return;
        }
        Assert.Single(_robot.Messages, m => m.Contains("path=Provider binding=automatic status=Attached"));
        Assert.Empty(Warnings);
        // Nothing before the attach is lost, including the start of the run.
        Assert.Equal(["RunStarted", "Main:Executing", "Before:Executing", "Before:Closed", "After:Executing", "After:Closed",
            "Main:Closed", "RunCompleted"], _listener!.Seen);
        if (value != null) Assert.Equal((Trace, Span), (_run!.TraceId, _run.Trace.Parent!.SpanId));
        else Assert.Null(_run!.Trace.Parent);
    }

    [Fact]
    public void AVariableInTheEnvironmentIsNoRequestButTheOperatorCanMakeOne()
    {
        Environment.SetEnvironmentVariable("TRACEPARENT", Parent);
        Invoke(Child(), null, null);
        Assert.Null(_listener);

        // Operations can turn it on for a machine. Then the environment supplies the caller as usual.
        Environment.SetEnvironmentVariable(Setting, "always");
        Invoke(Child(), null, null);
        Assert.Equal((Trace, Span), (_run!.TraceId, _run.Trace.Parent!.SpanId));
    }

    [Theory]
    [InlineData("SUPER_DISABLED", "true")]
    [InlineData(Setting, "Never")]
    public void TheOperatorCanTurnItOffForEveryProcess(string variable, string value)
    {
        _settings[SuperExtensionsSettingKeys.AutomaticAttach] = "Always";
        Environment.SetEnvironmentVariable(variable, value);
        Invoke(Child("in_TraceParent"), "in_TraceParent", Parent);
        Assert.Null(_listener);
        Assert.Empty(Warnings);
    }

    [Theory]
    [InlineData("in_TraceParent", "00-not-a-context", "SUPER-D022")]
    [InlineData(SuperExtensionsSettingKeys.AutomaticAttach, "2", "SUPER-D004")]
    [InlineData(SuperExtensionsSettingKeys.AutomaticAttach, "asset:Missing", "SUPER-D004")]
    public void AnUnusableRequestDoesNotAttachAndSaysSoOnce(string name, string value, string code)
    {
        bool context = name == "in_TraceParent";
        if (!context) _settings[name] = value;
        Invoke(Child("in_TraceParent"), "in_TraceParent", context ? value : Parent);
        Assert.Null(_listener);
        var warning = Assert.Single(Warnings);
        Assert.Contains(code, warning);
        Assert.DoesNotContain("not-a-context", warning);
    }

    [Fact]
    public void AFailedAttachNeverFailsTheWorkflow()
    {
        // This policy fails a job whose Super Initialize cannot attach. This workflow has none.
        _settings[SuperExtensionsSettingKeys.FailJobOnAttachFailure] = true;
        _settings[SuperExtensionsSettingKeys.RedactionPolicy] = "{";
        Invoke(Child("in_TraceParent"), "in_TraceParent", Parent);
        Assert.Null(_listener);
        Assert.Contains("binding=automatic", Assert.Single(Warnings));
    }

    [Theory]
    [InlineData(SuperExtensionsSettingKeys.RedactionPolicy, "{", false)]
    [InlineData(SuperExtensionsSettingKeys.RedactionPolicy, "{", true)]
    [InlineData(SuperExtensionsSettingKeys.AllowedExtensionTypes, "asset:Missing", false)]
    [InlineData(SuperExtensionsSettingKeys.AllowedExtensionTypes, "asset:Missing", true)]
    public void AFailedAttachLeavesTheSettingsOfTheActivitiesAlone(string key, string value, bool load)
    {
        _settings[key] = value;
        SuperStatus? status = null;
        bool failed = true;
        var steps = new Sequence();
        if (load) steps.Activities.Add(new Load { Valid = true });
        steps.Activities.Add(new Look
        {
            See = context =>
            {
                status = SuperExtensions.StatusForRun(context);
                // Get OAuth Token starts like this and faults if the settings of its run have failed.
                var settings = SuperExtensions.SettingsForRun(context);
                Assert.NotNull(OutboundHttp.Resolve(settings));
                failed = ((RunConfiguration)settings).Failed;
            }
        });
        Invoke(Child("in_TraceParent", steps), "in_TraceParent", Parent);
        Assert.Null(_listener);
        Assert.False(failed);
        // The status still describes the attempt.
        Assert.Equal((SuperAttachState.Failed, true), (status!.Attach!.State, status.ConfigurationFailed));
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData("Always", null, true)]
    // The attach fails, so the scope runs as if nobody had asked for one.
    [InlineData("Always", "{", false)]
    public void AScopeAsksAPolicyOnlyIfTheWorkflowIsAttached(string? setting, string? redaction, bool attached)
    {
        if (setting != null) _settings[SuperExtensionsSettingKeys.AutomaticAttach] = setting;
        if (redaction != null) _settings[SuperExtensionsSettingKeys.RedactionPolicy] = redaction;
        var policy = new Allow();
        SuperExtensions.Register(policy);
        try
        {
            // The attach waits for the first step of the scope, which therefore runs without a policy.
            var scope = new SuperScope { Activities = { new Load { Valid = true }, new WriteMessage { DisplayName = "Step" } } };
            Invoke(Child(first: scope), null, null);
        }
        finally { SuperExtensions.Clear(); }
        Assert.Equal(attached ? ["Step"] : [], policy.Asked);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("_instance")]
    public void AMissingRuntimeMemberDoesNotFailTheWorkflow(string? missing)
    {
        var resolver = LiveExecutionHook.Resolver;
        try
        {
            LiveExecutionHook.Resolver = missing == null
                ? new FaultyResolver(beforeLookup: () => throw new InvalidOperationException("private host detail"))
                : new FaultyResolver(missing);
            Invoke(Child("in_TraceParent"), "in_TraceParent", Parent);
        }
        finally { LiveExecutionHook.Resolver = resolver; }
        Assert.Null(_listener);
        Assert.DoesNotContain(Warnings, m => m.Contains("private host detail"));
    }

    [Fact]
    public void AWorkflowWithSuperInitializeWaitsForIt()
    {
        _settings[SuperExtensionsSettingKeys.AutomaticAttach] = "Always";
        RunContext? before = null;
        Invoke(new Sequence
        {
            DisplayName = "Main",
            Activities = { new Look { See = c => before = SuperExtensions.ContextForRun(c) }, new SuperInitialize(), Read() }
        }, null, null);
        Assert.Null(before);
        Assert.NotNull(_run);
        Assert.Single(_robot.Messages, m => m.Contains("binding=initial"));
        Assert.DoesNotContain(_robot.Messages, m => m.Contains("binding=automatic"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnIdleProviderLeavesRoomForAnExplicitAttach(bool hostTracks)
    {
        // AttachToCurrentWorkflow uses the extensions of the process.
        var extension = new RecordingExtension();
        SuperExtensions.Register(extension);
        try
        {
            var root = new Sequence
            {
                Activities =
                {
                    new GetSuperStatus(), new Look { See = c => SuperExtensions.AttachToCurrentWorkflow(c) },
                    new WriteMessage { DisplayName = "Later" }
                }
            };
            var invoker = new WorkflowInvoker(root);
            if (hostTracks) invoker.Extensions.Add(new NoRecords());
            invoker.Invoke(Timeout);
        }
        finally { SuperExtensions.Clear(); }
        Assert.Equal(["Executing", "Closed"], extension.Events.Where(e => e.Name == "Later").Select(e => e.State));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void AChildThatLoadsItsSettingsAttachesAfterwards(bool valid, bool linked)
    {
        var load = new Load { Valid = valid };
        var root = Child("in_TraceParent", new TryCatch
        {
            Try = load,
            Catches = { new Catch<InvalidOperationException>() }
        });
        Invoke(root, "in_TraceParent", linked ? Parent : null);
        Assert.Equal(valid && linked, _listener != null);
        if (_listener == null) return;
        Assert.Equal("Main:Executing", _listener.Seen[1]);
        Assert.Equal(1, _listener.Threshold);
        Assert.Equal(Trace, _run!.TraceId);
    }

    [Theory]
    [InlineData("Linked", true, null, true)]
    [InlineData("Linked", true, "Always", true)]
    [InlineData("Linked", true, "Never", false)]
    [InlineData("Linked", true, "asset:Missing", false)]
    [InlineData("Always", false, null, true)]
    [InlineData("Always", false, "Linked", false)]
    [InlineData("Always", true, "Linked", true)]
    // The runtime has already left out the events that an attach needs.
    [InlineData("Linked", false, "Always", false)]
    [InlineData("Never", true, "Always", false)]
    public void LoadedSettingsCanTurnTheAttachOffButNotOn(string setting, bool linked, string? loaded, bool attached)
    {
        _settings[SuperExtensionsSettingKeys.AutomaticAttach] = setting;
        Invoke(Child("in_TraceParent", new Load { Valid = true, Mode = loaded }), "in_TraceParent", linked ? Parent : null);
        Assert.Equal(attached, _listener != null);
        Assert.Equal(attached ? 1 : 0, _robot.Messages.Count(m => m.Contains("binding=automatic status=Attached")));
        if (loaded == "asset:Missing") Assert.Contains("SUPER-D004", Assert.Single(Warnings));
        else Assert.Empty(Warnings);
        if (attached) Assert.Equal(["RunStarted", "Main:Executing", "Before:Executing"], _listener!.Seen.Take(3));
    }

    [Theory]
    [InlineData("Linked", true)]
    [InlineData("Never", false)]
    public async Task AResumedChildFollowsTheSettingOfItsNewHost(string setting, bool attached)
    {
        await Resume(new WaitForSignal(), () => _settings[SuperExtensionsSettingKeys.AutomaticAttach] = setting);
        Assert.Equal(attached ? (Trace, 2) : default, _run is { } run ? (run.TraceId, run.Segment) : default);
        Assert.Equal(attached, _robot.Messages.Any(m => m.Contains("binding=reload")));
        Assert.Empty(Warnings);
    }

    [Theory]
    [InlineData("_instance")]
    [InlineData("GetExtension")]
    [InlineData(null)]
    public async Task AHostWithAnotherRuntimeCanStillLoadASuspendedChild(string? missing)
    {
        var resolver = LiveExecutionHook.Resolver;
        try
        {
            await Resume(new WaitForSignal(), () => LiveExecutionHook.Resolver = missing == null
                ? new FaultyResolver(beforeLookup: () => throw new InvalidOperationException("private host detail"))
                : new FaultyResolver(missing));
        }
        finally { LiveExecutionHook.Resolver = resolver; }
        Assert.Null(_run);
        Assert.DoesNotContain(_robot.Messages, m => m.Contains("binding=reload") || m.Contains("private host detail"));
    }

    [Fact]
    public async Task AScopeStillRunsIfItsWorkflowCannotAttachAgain()
    {
        var policy = new Allow();
        SuperExtensions.Register(policy);
        try
        {
            await Resume(new SuperScope { Activities = { new WaitForSignal { DisplayName = "Pause" }, new WriteMessage { DisplayName = "Step" } } },
                () => _settings[SuperExtensionsSettingKeys.RedactionPolicy] = "{");
        }
        finally { SuperExtensions.Clear(); }
        Assert.Null(_run);
        Assert.Contains("binding=reload", Assert.Single(Warnings));
        // Only the first part had a policy.
        Assert.Equal(["Pause"], policy.Asked);
    }

    // Suspend the child on one host and complete it on another one.
    private async Task Resume(Activity step, Action between)
    {
        var store = new MemoryInstanceStore();
        var root = Child("in_TraceParent", step);
        async Task<Guid> Part(WorkflowApplication app, Action start)
        {
            var unloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Exception? fault = null;
            app.InstanceStore = store;
            app.Extensions.Add((IExecutorRuntime)(object)_robot);
            app.PersistableIdle = _ => PersistableIdleAction.Unload;
            app.Completed = e => fault = e.TerminationException;
            app.Unloaded = _ => { if (fault == null) unloaded.TrySetResult(); else unloaded.TrySetException(fault); };
            app.Aborted = e => unloaded.TrySetException(e.Reason);
            start();
            await unloaded.Task.WaitAsync(Timeout);
            return app.Id;
        }

        var first = new WorkflowApplication(root, new Dictionary<string, object> { ["in_TraceParent"] = Parent });
        var id = await Part(first, () => first.Run(Timeout));
        _robot.Messages.Clear();
        _robot.Entries.Clear();
        _run = null;
        between();
        var second = new WorkflowApplication(root);
        await Part(second, () =>
        {
            second.Load(id, Timeout);
            second.ResumeBookmark(WaitForSignal.BookmarkName, null, Timeout);
        });
    }

    private Activity Child(string? argument = null, Activity? first = null)
    {
        Sequence Body()
        {
            var body = new Sequence { DisplayName = "Main", Activities = { new WriteMessage { DisplayName = "Before" } } };
            if (first != null) body.Activities.Add(first);
            body.Activities.Add(Read());
            body.Activities.Add(new WriteMessage { DisplayName = "After" });
            return body;
        }
        var child = new DynamicActivity { DisplayName = "Child", Implementation = Body };
        if (argument != null) child.Properties.Add(new() { Name = argument, Type = typeof(InArgument<string>) });
        return child;
    }

    private Look Read() => new()
    {
        See = context =>
        {
            _run = SuperExtensions.ContextForRun(context);
            _listener = SuperExtensions.ForRun(context).OfType<Listener>().SingleOrDefault();
        }
    };

    private void Invoke(Activity root, string? argument, string? value)
    {
        var invoker = new WorkflowInvoker(root);
        invoker.Extensions.Add((IExecutorRuntime)(object)_robot);
        invoker.Invoke(argument == null || value == null ? new Dictionary<string, object>()
            : new Dictionary<string, object> { [argument] = value }, Timeout);
    }

    /// <summary>Stands for any activity of a package that uses Super Extensions.</summary>
    private sealed class Look : CodeActivity
    {
        internal required Action<ActivityContext> See { get; init; }

        protected override void CacheMetadata(CodeActivityMetadata metadata)
        {
            base.CacheMetadata(metadata);
            SuperExtensions.RegisterConfiguration(metadata);
        }

        protected override void Execute(CodeActivityContext context) => See(context);
    }

    /// <summary>Installs settings as Load Configuration does.</summary>
    private sealed class Load : CodeActivity, ILoadsConfiguration
    {
        internal required bool Valid { get; init; }
        internal string? Mode { get; init; }

        protected override void Execute(CodeActivityContext context)
        {
            if (!Valid) throw new InvalidOperationException("No file");
            var state = SuperExtensions.StateFor(context);
            _ = SuperExtensions.SettingsForRun(context);
            var original = state.Current!;
            var loaded = new Dictionary<string, string> { [SuperExtensionsSettingKeys.FailureThreshold] = "1" };
            if (Mode != null) loaded[SuperExtensionsSettingKeys.AutomaticAttach] = Mode;
            var prepared = new RunConfiguration(original.Project, original.Runtime, loaded, state: state);
            SuperExtensions.InstallConfiguration(context, original, prepared);
        }
    }

    private sealed class Allow : ISuperScopeInterceptor
    {
        internal List<string> Asked { get; } = [];
        public string Name => nameof(Allow);

        public SuperScopeDecision BeforeSchedule(SuperScopeContext context)
        {
            Asked.Add(context.DisplayName);
            return SuperScopeDecision.Allow;
        }
    }

    private sealed class NoRecords : System.Activities.Tracking.TrackingParticipant
    {
        public NoRecords() => TrackingProfile = new() { Name = "Super.Tests.NoRecords" };
        protected override void Track(System.Activities.Tracking.TrackingRecord record, TimeSpan timeout) { }
    }

    public sealed class Listener : IWorkflowEventExtension
    {
        internal List<string> Seen { get; } = [];
        internal int Threshold { get; private set; }
        public string Name => nameof(Listener);
        public bool AppliesTo(Activity activity) => activity is Sequence or WriteMessage;
        public WorkflowEvents Subscriptions => WorkflowEvents.Lifecycle;
        public void OnBeforeExecute(ExtensionExecutionContext context) => Seen.Add($"{context.Activity.Name}:{context.State}");
        public void OnAfterExecute(ExtensionExecutionContext context) => Seen.Add($"{context.Activity.Name}:{context.State}");
        public void OnRunCompleted(RunCompletedEvent e) => Seen.Add("RunCompleted");

        public void OnRunStarted(WorkflowEvent e)
        {
            Threshold = SuperExtensionsSettings.ReadFailureThreshold(RuntimeScope.Settings);
            Seen.Add("RunStarted");
        }
    }
}
