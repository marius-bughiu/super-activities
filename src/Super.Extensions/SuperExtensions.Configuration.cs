using System.Activities;
using System.Diagnostics.CodeAnalysis;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

// Workflow-local storage also serves activities that execute before Super Initialize.
// Never key a cache of credentials by process, project or a persisted workflow ID.
internal sealed class RunConfigurationState
{
    internal RunConfiguration? Current { get; set; }
    internal bool HostOnly { get; set; }
    internal Dictionary<string, string?> ProviderAssets { get; } = new(StringComparer.Ordinal);
    // An extension worker can survive an explicit configuration retry. All
    // bindings of this workflow must protect each other's resolved credentials.
    internal HashSet<string> SensitiveValues { get; } = new(StringComparer.Ordinal);
}

public static partial class SuperExtensions
{
    /// <summary>Share a workflow-local resolver between activities even when Super Initialize is absent.</summary>
    public static void RegisterConfiguration(CodeActivityMetadata metadata) =>
        metadata.AddDefaultExtensionProvider(static () => new RunConfigurationState());

    /// <summary>Effective settings during synchronous activation and callbacks, when available.</summary>
    [Experimental("SUPEREXP001")]
    public static IConfigurationResolver? CurrentConfiguration => RuntimeScope.Settings as IConfigurationResolver;

    /// <summary>Resolve a setting using the sources selected for the executing workflow.</summary>
    [Experimental("SUPEREXP001")]
    public static IConfigurationResolver ConfigurationForRun(ActivityContext context) => Configuration(context);

    /// <summary>Read effective settings and project defaults for this workflow, including before initialization.</summary>
    public static IActivitiesSettingsReader SettingsForRun(ActivityContext context) => Configuration(context);

    /// <summary>Whether this run has disabled the specified extension or failed configuration checks.</summary>
    public static bool IsDisabled<T>(ActivityContext context) where T : IActivityExtension
    {
        var configuration = Configuration(context);
        if (configuration.Disabled) configuration.AnnounceDisabled(context.GetExtension<IExecutorRuntime>());
        return configuration.IsDisabled(typeof(T));
    }

#pragma warning disable SUPEREXP001
    private static RunConfiguration Configuration(ActivityContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var dispatcher = context.GetExtension<ExtensionDispatchTrackingParticipant>();
        var state = dispatcher?.HostConfiguration ?? context.GetExtension<RunConfigurationState>();
        if (state?.Current is { } current && (!state.HostOnly || current.Disabled || current.Failed))
            return current;
        // The compatibility hook attaches to CoreWF's tracking provider. It does
        // not appear in the host's public extension collection.
        if (state == null && (dispatcher ?? TryDispatcherFor(context, requireReady: false))?.Configuration is { } active)
            return active;
        var runtime = context.GetExtension<IExecutorRuntime>();
        var host = state?.HostOnly == true;
        if (host && runtime == null) return state!.Current!;
        var resolver = new RunConfiguration(runtime: runtime, state: state,
            provider: context.GetExtension<IConfigurationAssetProvider>(),
            policy: context.GetExtension<IConfigurationPolicy>(),
            getProject: () => runtime?.HasFeature(ExecutorFeatureKeys.Settings) == true
                ? runtime.Settings : dispatcher?.HostSettings);
        if (state != null)
        {
            state.Current = resolver;
            state.HostOnly = false;
        }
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
