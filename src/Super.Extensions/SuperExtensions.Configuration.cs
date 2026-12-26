using System.Activities;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

// Workflow-local storage also serves activities that execute before Super Initialize.
// Never key a cache of credentials by process, project or a persisted workflow ID.
internal sealed class RunConfigurationState : IDisposable
{
    internal RunHealth Health { get; } = new();
    /// <summary>The operator's policy for all bindings of this workflow, and whether a Robot was known when it was read.</summary>
    internal (CentralPolicy Central, bool Robot)? Policy { get; set; }
    internal object PolicyGate { get; } = new();
    /// <summary>A workflow initializes Super again after its policy blocked the first attempt.</summary>
    internal bool RetryPolicy { get; set; }
    private RunConfiguration? _current;
    internal RunConfiguration? Current
    {
        get => _current;
        set
        {
            // Explicit initialization can supersede an earlier standalone binding.
            if (!ReferenceEquals(value, _current))
            {
                ValueRedaction.Report(_current);
                Health.Sinks.ResetChecks();
            }
            _current = value;
        }
    }
    /// <summary>The settings of an automatic attach. Activities keep using <see cref="Current"/>.</summary>
    internal RunConfiguration? Automatic { get; set; }
    /// <summary>What the dispatcher uses, for status and diagnostics.</summary>
    internal RunConfiguration? Binding => Automatic ?? Current;
    internal bool HostOnly { get; set; }
    internal IActivitiesSettingsReader? HostDefaults { get; init; }
    internal Dictionary<string, string?> ProviderAssets { get; } = new(StringComparer.Ordinal);
    // An extension worker can survive an explicit configuration retry. All
    // bindings of this workflow must protect each other's resolved credentials.
    internal HashSet<string> SensitiveValues { get; } = new(StringComparer.Ordinal);
    /// <summary>The credentials among them. The others are asset values of ordinary settings.</summary>
    internal HashSet<string> Credentials { get; } = new(StringComparer.Ordinal);
    /// <summary>The credentials and the secrets that activities have read, for the redaction of every text.</summary>
    internal SecretFingerprints Secrets { get; } = new();

    public void Dispose()
    {
        Health.Finish(Binding);
        ValueRedaction.Report(Current);
    }
}

public static partial class SuperExtensions
{
    // Older hosts may provide neither workflow service. Follow AttachCore's
    // per-instance key so even a failed attempt and its retry share one state.
    private static readonly ConditionalWeakTable<object, RunConfigurationState> FallbackStates = new();

    internal static RunConfigurationState StateFor(ActivityContext context)
    {
        var state = context.GetExtension<ExtensionDispatchTrackingParticipant>()?.HostConfiguration
            ?? context.GetExtension<RunConfigurationState>();
        if (state != null) return state;
        try { return FallbackStates.GetValue(AttachKey(context), static _ => new()); }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Standalone activities can still read their own settings even if
            // the guarded hook is unavailable. AttachCore reports hook failures.
            return new RunConfigurationState();
        }
    }

    /// <summary>
    /// Share a workflow-local resolver between activities even when Super Initialize is absent, and register
    /// the provider that can attach by itself when the caller or the operator asks for it.
    /// </summary>
    public static void RegisterConfiguration(CodeActivityMetadata metadata)
    {
        metadata.AddDefaultExtensionProvider(static () => new RunConfigurationState());
        metadata.AddDefaultExtensionProvider(static () => new ExtensionDispatchTrackingParticipant());
    }

    /// <inheritdoc cref="RegisterConfiguration(CodeActivityMetadata)"/>
    public static void RegisterConfiguration(NativeActivityMetadata metadata)
    {
        metadata.AddDefaultExtensionProvider(static () => new RunConfigurationState());
        metadata.AddDefaultExtensionProvider(static () => new ExtensionDispatchTrackingParticipant());
    }

    /// <summary>Effective settings during synchronous activation and callbacks, when available.</summary>
    [Experimental("SUPEREXP001")]
    public static IConfigurationResolver? CurrentConfiguration => RuntimeScope.Settings as IConfigurationResolver;

    /// <summary>Resolve a setting using the sources selected for the executing workflow.</summary>
    [Experimental("SUPEREXP001")]
    public static IConfigurationResolver ConfigurationForRun(ActivityContext context) => Configuration(context);

    /// <summary>Read effective settings and project defaults for this workflow, including before initialization.</summary>
    public static IActivitiesSettingsReader SettingsForRun(ActivityContext context) => Configuration(context);

    // Install only a fully validated snapshot, on the workflow thread. Another
    // parallel branch may have initialized or replaced the resolver during I/O.
    internal static void InstallConfiguration(ActivityContext context, RunConfiguration original, RunConfiguration prepared)
    {
        var state = StateFor(context);
        if (!ReferenceEquals(state.Current, original) || original.Bound || original.Failed && !original.AwaitsLevel)
            throw new ConfigurationFailure("Load settings once before initializing Super.");
        prepared.EnsureValid();
        if (context.GetExtension<ExtensionDispatchTrackingParticipant>() is { HostConfiguration: not null } dispatcher)
        {
            // A self-hosted run can receive callbacks without Super Initialize.
            var threshold = SuperExtensionsSettings.ReadFailureThreshold(prepared);
            var policy = CapturePolicy.Create(prepared, CapturePolicy.SelfHostedProjectDirectory(), prepared.Runtime);
            dispatcher.ApplyConfiguration(prepared, policy, threshold);
        }
        state.Current = prepared;
        state.HostOnly = false;
        context.GetExtension<ExtensionDispatchTrackingParticipant>()?.ConfigurationLoaded(state);
    }

    /// <summary>Whether this run has disabled the specified extension or failed configuration checks.</summary>
    public static bool IsDisabled<T>(ActivityContext context) where T : IActivityExtension
    {
        var configuration = Configuration(context);
        if (configuration.Disabled)
        {
            // Standalone activities share the disable notice with a later initializer
            // but only an actual initialization attempt can supply an attach result.
            configuration.Health.Start(new(SuperAttachState.Disabled), context.GetExtension<IExecutorRuntime>(),
                configuration, initialization: false);
        }
        return configuration.Excludes(typeof(T));
    }

    /// <summary>
    /// Whether the operator turned Super off, also for a workflow without Super Initialize, whose settings nobody has
    /// read yet. An activity that only wants to explain why it does nothing must not fail here.
    /// </summary>
    internal static bool IsTurnedOff(ActivityContext context)
    {
        try { return (StateFor(context).Binding ?? Configuration(context)).Disabled; }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return false; }
    }

#pragma warning disable SUPEREXP001
    private static RunConfiguration Configuration(ActivityContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var state = StateFor(context);
        // A Robot can supply the capture level that the host lacks, so read its settings too.
        if (state.Current is { } current && (!state.HostOnly || current.Disabled || current.Failed && !current.AwaitsLevel))
            return current;
        var runtime = context.GetExtension<IExecutorRuntime>();
        var host = state.HostOnly;
        if (host && runtime == null) return state.Current!;
        var dispatcher = context.GetExtension<ExtensionDispatchTrackingParticipant>();
        var resolver = new RunConfiguration(runtime: runtime, state: state,
            provider: context.GetExtension<IConfigurationAssetProvider>(),
            policy: context.GetExtension<IConfigurationPolicy>(),
            getProject: () => runtime == null ? dispatcher?.HostSettings
                : runtime.HasFeature(ExecutorFeatureKeys.Settings) ? runtime.Settings : null);
        state.Current = resolver;
        state.HostOnly = false;
        // A standalone activity can be the first place the Robot becomes visible.
        // Switch callbacks and activities together when replacing host-only defaults.
        if (host && dispatcher != null)
        {
            if (resolver.Disabled) dispatcher.Stop();
            else
            {
                var threshold = SuperExtensionsSettings.ReadFailureThreshold(resolver);
                var policy = CapturePolicy.Create(resolver, CapturePolicy.SelfHostedProjectDirectory(), runtime);
                if (resolver.Failed) dispatcher.Suspend();
                else dispatcher.ApplyConfiguration(resolver, policy, threshold);
            }
        }
        return resolver;
    }
#pragma warning restore SUPEREXP001
}
