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
    internal Dictionary<string, string?> ProviderAssets { get; } = new(StringComparer.Ordinal);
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
        if (state?.Current != null) return state.Current;
        if (dispatcher?.Configuration is { } active && dispatcher.Initialized) return active;
        var runtime = context.GetExtension<IExecutorRuntime>();
        var resolver = new RunConfiguration(runtime: runtime, state: state,
            provider: context.GetExtension<IConfigurationAssetProvider>(),
            policy: context.GetExtension<IConfigurationPolicy>(),
            getProject: () => runtime?.HasFeature(ExecutorFeatureKeys.Settings) == true
                ? runtime.Settings : dispatcher?.HostSettings);
        if (state != null) state.Current = resolver;
        return resolver;
    }
#pragma warning restore SUPEREXP001
}
