using System.Activities;
using System.Activities.Tracking;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

/// <summary>When a workflow without Super Initialize may attach. The names are the values of the setting.</summary>
internal enum AutomaticAttach
{
    /// <summary>Only if the caller passed a trace context in the workflow argument.</summary>
    Linked,
    Always,
    Never
}

/// <summary>An activity that installs the run's settings, so nothing may attach before it.</summary>
internal interface ILoadsConfiguration { }

// Every activity of a package that uses Super Extensions registers this provider. In a workflow without Super Initialize it stays idle
// unless the caller or the operator asked for telemetry.
internal sealed partial class ExtensionDispatchTrackingParticipant
{
    private AutomaticAttach _automatic = AutomaticAttach.Never;
    private bool _loadsConfiguration;
    private TraceInputs? _awaitingConfiguration;

    /// <summary>This provider ignores its workflow. Another dispatcher can still attach to it.</summary>
    internal bool Declined { get; private set; }
    /// <summary>Not attached and nobody requires it, so the workflow runs as if the provider were absent.</summary>
    internal bool Idle => Declined || _awaitingConfiguration != null;
    /// <summary>
    /// Attached without Super Initialize. Its settings stay apart from those that activities read, so
    /// telemetry cannot change what the workflow does.
    /// </summary>
    internal bool Automatic { get; private set; }
    /// <summary>The host loaded a saved workflow, so its first activity does not start here.</summary>
    internal bool Reloaded { get; set; }

    // Hosts can run one definition many times, and a declined run needs no map of its activities.
    private static readonly ConditionalWeakTable<Activity, StrongBox<bool>> Initializers = new();

    private bool HasInitializer() => _root != null && Initializers.GetValue(_root, _ =>
        new(EnsureMap().Values.Any(static item => item.Activity is SuperInitialize))).Value;

    // The workflow resumes on a Robot that can have other settings or another runtime. An exception would
    // leave the host's load, and the job could not continue.
    internal bool MayResume()
    {
        try
        {
            Automatic = !HasInitializer();
            if (!Automatic || ReadAutomaticAttach() != AutomaticAttach.Never) return true;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { WarnNotAttached(ex); }
        Decline();
        return false;
    }

    internal void Decline()
    {
        Declined = true;
        _automatic = AutomaticAttach.Never;
        _early = null;
    }

    // Runs inside the runtime's first flush, where an exception would abort the workflow.
    private WorkflowEvents PrepareAutomatic()
    {
        bool asked = false;
        try
        {
            asked = _root != null &&
                TypeDescriptor.GetProperties(_root).Find(TraceContextSource.ParentArgument, ignoreCase: true) != null;
            var mode = Reloaded || Declined ? AutomaticAttach.Never : ReadAutomaticAttach();
            if (mode == AutomaticAttach.Always || mode == AutomaticAttach.Linked && asked)
            {
                _automatic = mode;
                _loadsConfiguration = EnsureMap().Values.Any(static item => item.Activity is ILoadsConfiguration);
                // The extensions and what they subscribe to are unknown until the arguments have values.
                return WorkflowEvents.All;
            }
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            if (asked) WarnNotAttached(ex);
        }
        Decline();
        return WorkflowEvents.None;
    }

    private static void WarnNotAttached(Exception ex) => RunHealth.Warn("SUPER-D003",
        $"Super could not decide whether to attach automatically ({ex.GetType().FullName}), so this workflow runs without extensions.");

    /// <param name="loaded">The settings of Load Configuration, if it has run.</param>
    private AutomaticAttach ReadAutomaticAttach(RunConfigurationState? loaded = null)
    {
        T? Service<T>() where T : class => _persistence!.GetExtension(typeof(T)) as T;
        var runtime = Service<IExecutorRuntime>();
        // Warnings before the attach belong in the job's log too.
        _runtime ??= runtime;
#pragma warning disable SUPEREXP001
        // Do not install this resolver. Load Configuration or the attach itself does that.
        var settings = loaded?.Current?.Copy(loaded) ?? new RunConfiguration(runtime: runtime, provider: Service<IConfigurationAssetProvider>(),
            policy: Service<IConfigurationPolicy>(), state: Service<RunConfigurationState>(),
            getProject: () => runtime?.HasFeature(ExecutorFeatureKeys.Settings) == true ? runtime.Settings : null);
#pragma warning restore SUPEREXP001
        if (settings.Disabled || settings.Failed) return AutomaticAttach.Never;
        using var scope = new RuntimeScope(runtime, settings);
        try
        {
            var text = settings.ResolveOptional(SuperExtensionsSettingKeys.AutomaticAttach);
            if (string.IsNullOrWhiteSpace(text)) return AutomaticAttach.Linked;
            if (SuperExtensionsSettings.TryParseAutomaticAttach(text, out var mode)) return mode;
        }
        catch (ConfigurationFailure) { }
        RunHealth.Warn("SUPER-D004", "Super could not read \"Automatic attach\", so workflows without Super Initialize do not attach.");
        return AutomaticAttach.Never;
    }

    // The root's arguments have their values when it starts. Only the two trace arguments are read.
    private void StartAutomatic(ActivityStateRecord root)
    {
        var mode = _automatic;
        _automatic = AutomaticAttach.Never;
        TraceInputs trace;
        try
        {
            var arguments = new ActivityStateRecord(root.InstanceId, root.RecordNumber, root.Activity, root.State).Arguments;
            string? Read(string name) =>
                arguments.FirstOrDefault(pair => pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value as string;
            trace = new(Read(TraceContextSource.ParentArgument), Read(TraceContextSource.StateArgument));
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            WarnNotAttached(ex);
            Decline();
            return;
        }
        if (!Allows(mode, trace))
        {
            if (!string.IsNullOrWhiteSpace(trace.TraceParent))
                RunHealth.Warn(TraceContextSource.DiagnosticCode, "Super ignored a malformed trace context from " +
                    "the workflow arguments, so this workflow runs without extensions.");
            Decline();
        }
        else if (_loadsConfiguration) _awaitingConfiguration = trace;
        else AttachAutomatically(trace);
    }

    private static bool Allows(AutomaticAttach mode, TraceInputs trace) => mode == AutomaticAttach.Always ||
        mode == AutomaticAttach.Linked && TraceContext.TryParse(trace.TraceParent, null, out _, out _);

    /// <summary>
    /// Load Configuration has installed the settings that an automatic attach waits for. They can turn it off. They
    /// cannot turn it on, because the runtime selects the events of a workflow before its first activity.
    /// </summary>
    internal void ConfigurationLoaded(RunConfigurationState state)
    {
        if (_awaitingConfiguration is not { } trace || Initialized) return;
        _awaitingConfiguration = null;
        var mode = AutomaticAttach.Never;
        try { mode = ReadAutomaticAttach(state); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { WarnNotAttached(ex); }
        if (Allows(mode, trace)) AttachAutomatically(trace);
        else Decline();
    }

    private void AttachAutomatically(TraceInputs trace)
    {
        Automatic = true;
        var (status, _, _) = SuperAttacher.Automatic(this, _persistence!.GetExtension, trace);
        if (status.State != SuperAttachState.Attached) Decline();
    }
}
