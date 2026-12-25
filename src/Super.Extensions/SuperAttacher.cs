using System.Activities;
using TraceEventType = System.Diagnostics.TraceEventType;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

/// <summary>
/// What <see cref="SuperInitialize"/> does: bind to the Robot runtime, discover the project's declared extensions
/// and attach the dispatcher. A failure in any step is contained here. The outcome goes to
/// <see cref="SuperExtensions.GetAttachStatus"/>, a failure is logged once, and the caller fails the job only
/// when this run's project settings ask for it.
/// </summary>
internal static class SuperAttacher
{
    /// <summary>
    /// The running process's project folder, whose <c>project.json</c> holds <c>excludedLoggedData</c>: from the
    /// Robot's job information, which names the process's folder also when Super Initialize runs inside a library,
    /// otherwise null. Never use the working directory to authorize extension loading.
    /// </summary>
    private static string? ProjectDirectory(JobInformation job)
    {
        if (!string.IsNullOrWhiteSpace(job.ProjectDirectory)) return job.ProjectDirectory;

        // Some hosts supply a separate workflow extension instead of job metadata on the executor.
        try
        {
            if (SuperExtensions.GetActivationExtension<IRunningJobInformation>()?.ProjectDirectory is { Length: > 0 } directory)
            {
                return directory;
            }
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // No trusted project directory is available.
        }
        return null;
    }

    /// <returns>
    /// The outcome, the exception behind a failure, and whether to fail the job: true only for a failed
    /// attach when this run's project settings ask for it.
    /// </returns>
    public static (SuperAttachStatus Status, Exception? Error, bool FailJob) Attach(CodeActivityContext context, RunLabels labels,
        Dictionary<string, string>? configuration = null, Dictionary<string, SecureString>? credentials = null,
        TraceInputs trace = default)
        => Bind(context.WorkflowInstanceId, labels, context, inputs: configuration, credentials: credentials, trace: trace);

    // Publishing the persistence values happens before bookmark callbacks. Bind only the new
    // workflow instance's services. A load must not fail because tracking is unavailable.
    internal static void Resume(ExtensionDispatchTrackingParticipant dispatcher, Func<Type, object?> getExtension, SavedSegment earlier)
    {
        if (dispatcher.Instance is not { } proxy) return;
        var (status, _, _) = Bind(proxy.Id, default, resumed: dispatcher, reload: getExtension, earlier: earlier);
        if (dispatcher.Automatic && status.State != SuperAttachState.Attached) dispatcher.Decline();
    }

    // The root activity of a workflow without Super Initialize is starting. Nobody asked for a failure here.
    internal static (SuperAttachStatus Status, Exception? Error, bool FailJob) Automatic(
        ExtensionDispatchTrackingParticipant dispatcher, Func<Type, object?> getExtension, TraceInputs trace) =>
        Bind(dispatcher.Instance!.Id, default, resumed: dispatcher, reload: getExtension, trace: trace);

    // Code brings its own dispatcher and no workflow. Otherwise this is an initial attach, not a reload.
    internal static (SuperAttachStatus Status, Exception? Error, bool FailJob) Begin(
        ExtensionDispatchTrackingParticipant dispatcher, Guid id, Func<Type, object?> getExtension,
        Dictionary<string, string>? configuration, Dictionary<string, SecureString>? credentials, TraceInputs trace) =>
        Bind(id, default, resumed: dispatcher, reload: getExtension, inputs: configuration, credentials: credentials, trace: trace);

    private static (SuperAttachStatus Status, Exception? Error, bool FailJob) Bind(
        Guid id, RunLabels labels, CodeActivityContext? context = null,
        ExtensionDispatchTrackingParticipant? resumed = null, Func<Type, object?>? reload = null,
        Dictionary<string, string>? inputs = null, Dictionary<string, SecureString>? credentials = null,
        TraceInputs trace = default, SavedSegment? earlier = null)
    {
        string step = "read the Robot runtime";
        SuperAttachPath? path = resumed?.AttachPath;
        bool reloaded = earlier != null, automatic = !reloaded && resumed is { IsCode: false };
        string binding = reloaded ? "reload" : automatic ? "automatic" : "initial";
        SuperAttachStatus status;
        Exception? error = null;
        RunConfigurationState? state = null;
        RunConfiguration? resolver = null;
        IActivitiesSettingsReader? settings = null;
        IExecutorRuntime? runtime = null;
        ExtensionRegistry? pending = null;
        try
        {
            runtime = context != null ? context.GetExtension<IExecutorRuntime>() : (IExecutorRuntime?)reload!(typeof(IExecutorRuntime));
            step = "resolve configuration";
            T? Service<T>() where T : class => context != null
                ? context.GetExtension<T>() : reload!(typeof(T)) as T;
            state = context != null ? SuperExtensions.StateFor(context)
                : resumed?.HostConfiguration ?? Service<RunConfigurationState>() ?? new RunConfigurationState();
            // Activities of a workflow without Super Initialize never see the settings of its telemetry. An
            // exporter that lacks an asset must not fail them, and they can still load their own settings.
            bool separate = resumed?.Automatic == true;
            resolver = separate ? state.Current?.Copy(state) : state.Current;
            if (resolver is { Failed: true, Central.Blocks: true })
            {
                // A policy that blocks the run stops the attach before it changes anything else. So a retry only has to ask the
                // store again. What Load Configuration read stays, and everything else is new below.
                state.Policy = null;
                state.RetryPolicy = true;
                if (resolver.Layers != null) state.Current = resolver = resolver.Copy(state);
            }
            if (resolver?.Layers != null)
            {
                settings = resolver;
                // Do not discard a staged provider or silently change the same
                // setting between validation and sink activation.
                resolver.EnsureValid();
                if (inputs?.Count > 0 || credentials?.Count > 0)
                    throw new ConfigurationFailure("Supply overrides and credentials to Load Configuration.");
                inputs = null;
                credentials = null;
            }
            // A host can receive callbacks before any workflow services are available.
            // At explicit initialization bind those services and the Robot's project.
            if (resolver == null || resolver.Failed ||
                (!resolver.Disabled && !resolver.Bound &&
                    (inputs != null || credentials != null || state.HostOnly)))
            {
#pragma warning disable SUPEREXP001
                resolver = new RunConfiguration(null, runtime, inputs, credentials,
                    Service<IConfigurationAssetProvider>(), Service<IConfigurationPolicy>(), state: state,
                    getProject: () => runtime == null ? (resumed ?? context?.GetExtension<ExtensionDispatchTrackingParticipant>())?.HostSettings
                        : runtime.HasFeature(ExecutorFeatureKeys.Settings) ? runtime.Settings : null);
#pragma warning restore SUPEREXP001
                if (!separate)
                {
                    state.Current = resolver;
                    state.HostOnly = false;
                }
            }
            if (separate) state.Automatic = resolver;
            if (resolver.Disabled)
            {
                if (resolver.NamesPolicy)
                    DiagnosticLog.Write(runtime, "SUPER-D037", "SUPER_DISABLED turns off Super although the operator named a policy. " +
                        "Nothing in this run applies or reports the policy.", TraceEventType.Warning);
                (resumed ?? SuperExtensions.TryDispatcherFor(context!, requireReady: false))?.Stop();
                var disabled = new SuperAttachStatus(SuperAttachState.Disabled, step, Reason: "SUPER_DISABLED") { Path = path };
                resolver.Health.Start(disabled, runtime, resolver, binding);
                AttachStatusStore.Set(id, disabled);
                return (disabled, null, false);
            }
            settings = resolver;
            resolver.EnsureValid();
            using var scope = new RuntimeScope(runtime, settings, context, reload);
            // Log it at the start of the run, also when no activity asks for it.
            _ = resolver.TestProfile;
            step = "apply the operator's policy";
            // Without a valid policy a strict operator stops the run. ReportUnattached still sends one event that says so.
            if (resolver.Central.Blocks)
                resolver.Reject($"There is no valid policy ({resolver.Central.Reason}), and Super.Policy.FailMode does not permit a run without one.");
            resolver.EnsureValid();

            step = "attach the dispatcher";
            var previous = resumed ?? SuperExtensions.DispatcherFor(context!);
            var job = JobInformation.Empty;
            string? directory = null;
            bool applySettings = previous?.Initialized != true || !ReferenceEquals(previous.Configuration, resolver);
            if (applySettings)
            {
                job = JobInformation.Read(runtime);
                directory = runtime == null ? null : ProjectDirectory(job);
            }
            if (previous?.Initialized != true)
            {
                step = "discover extensions";
                pending = ExtensionDiscovery.Discover(
                    runtime == null ? Array.Empty<Assembly>() : ExtensionDiscovery.Dependencies(directory),
                    SuperExtensionsSettings.ReadAllowedExtensionTypes(settings),
                    previous?.Extensions, resolver);
                // A plugin can catch configuration errors during its constructor. Never
                // activate a partially configured registry or silently fall back to defaults.
                step = "resolve configuration";
                resolver.EnsureValid();
            }

            step = "resolve configuration";
            var policy = !applySettings ? null : CapturePolicy.Create(settings, runtime == null
                ? CapturePolicy.SelfHostedProjectDirectory() : directory ?? Environment.CurrentDirectory, runtime);
            var threshold = SuperExtensionsSettings.ReadFailureThreshold(settings);
            resolver.EnsureValid();
            step = "attach the dispatcher";
            var capturing = ExtensionsCapturingArguments(pending ?? previous!.Extensions);
            var (outcome, record) = resumed == null
                ? SuperExtensions.AttachCore(context!, capturing.Count > 0, settings, pending)
                : SuperExtensions.ConfirmRegistration(resumed);
            path = record.Path;
            resolver.Health.Observe(record.Dispatcher);
            if (pending != null)
            {
                var (caller, useJobKey) = TraceContextSource.Read(resolver, context, trace, automatic);
                record.Dispatcher.Initialize(pending, id, job, runtime, settings, labels, caller, useJobKey, earlier);
                pending = null;
            }
            if (outcome == AttachOutcome.RegisteredByHost)
            {
                RuntimeScope.LogTo(
                    runtime,
                    "the host registered the Super dispatcher itself (UseSuperExtensions), so Super Initialize attached no second dispatcher.",
                    TraceEventType.Verbose);
            }
            else if (outcome == AttachOutcome.AlreadyAttached && record.FirstRepeat())
            {
                // Another dispatcher would repeat every event.
                RuntimeScope.LogTo(
                    runtime,
                    "Super Initialize ran again in this workflow. The dispatcher is already attached, so this and any later Super Initialize in this run keep the same extensions and attach no second one.",
                    TraceEventType.Verbose);
            }

            // Replacing a failed resolver also replaces the dispatcher's capture
            // policy. Keep the sealed registry and any open circuit breakers.
            if (policy != null)
                record.Dispatcher.ApplyConfiguration(resolver, policy, threshold);
            record.Dispatcher.AnnouncePolicy(resolver, id);
            record.Dispatcher.ResumeSpans(earlier?.OpenSpans);

            // Replay only after the registry, settings, failure threshold and policy are final.
            record.Dispatcher.BindProvider(capturing.Count > 0);
            // Buffered callbacks can request more settings. An observer or the
            // dispatcher's exception guard can catch the resulting failure.
            step = "resolve configuration";
            resolver.EnsureValid();
            // Earlier explicit or host registrations keep their original capture choice.
            if (capturing.Count > 0 && !record.Dispatcher.CapturesArguments && record.FirstCaptureWarning())
            {
                DiagnosticLog.Write(
                    runtime, "SUPER-D015",
                    $"extension(s) {string.Join(", ", capturing.Select(n => $"'{n}'"))} ask for argument values, but the dispatcher attached to this workflow does not capture them, so they receive none. " +
                    (record.Path == SuperAttachPath.Host
                        ? "Pass captureArguments: true to UseSuperExtensions."
                        : "It was attached before they asked: by AttachToCurrentWorkflow without captureArguments, or by the host."),
                    TraceEventType.Warning);
            }

            resolver.Bound = true;
            record.Dispatcher.StartProvenance(directory);
            status = new SuperAttachStatus(SuperAttachState.Attached);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            if (ex is ConfigurationFailure)
                (resumed ?? SuperExtensions.TryDispatcherFor(context!, requireReady: false))?.SuspendAfterFailure(resolver);
            error = ex;
            var attach = ex as SuperAttachException;
            status = new SuperAttachStatus(
                SuperAttachState.Failed,
                attach?.Step ?? step,
                attach?.Member,
                $"{(attach is not null ? ExceptionGuard.SafeMessage(attach) : $"{ex.GetType().FullName}: {ExceptionGuard.SafeMessage(ex)}")} Runtime: {RuntimeFingerprint()}.");
        }
        finally
        {
            if (pending != null)
            {
                using var scope = new RuntimeScope(runtime, settings);
                pending.ReleaseOwned();
            }
        }

        bool failJob = !reloaded && !automatic && status.State == SuperAttachState.Failed &&
            (settings is RunConfiguration configuration ? configuration.FailJob() :
                SuperExtensionsSettings.ReadFailJobOnAttachFailure(settings));
        status = status with { Path = path };
        AttachStatusStore.Set(id, status);
        string? failure = null;
        if (status.State == SuperAttachState.Failed)
        {
            failure = reloaded
                    ? $"could not attach to this resumed workflow. Could not {status.Step}: {status.Reason}"
                    : automatic
                    ? $"could not attach to this workflow without Super Initialize. Could not {status.Step}: {status.Reason}"
                    : failJob && resolver?.PolicyFailsJob == true
                    ? $"could not attach to this workflow. Could not {status.Step}: {status.Reason} " +
                      $"{(resumed == null ? "Super Initialize" : "SuperCode.Begin")} throws, because the operator permits no run without the policy."
                    : failJob
                    ? $"could not attach to this workflow. Could not {status.Step}: {status.Reason} " +
                      $"{(resumed == null ? "Super Initialize" : "SuperCode.Begin")} throws, because Project Settings > Super Extensions > Fail the job if Super can't attach is on."
                    : $"could not attach to this workflow, so it runs without extensions. Could not {status.Step}: {status.Reason} " +
                      "To stop the job instead, turn on Project Settings > Super Extensions > Fail the job if Super can't attach.";
        }
        (state?.Health ?? new RunHealth()).Start(status, runtime, resolver, binding,
            failure, error is ConfigurationFailure);
        if (status.State == SuperAttachState.Failed && resolver != null) ReportUnattached(id, runtime, resolver, resumed, context, reload);
        return (status, error, failJob);
    }

    // A run that cannot attach delivers nothing. If a setting of the project is the reason, the project would get rid of
    // the policy without a trace. So the extensions of the project report it once with the operator's settings alone. If the
    // policy itself is the reason, the settings of the project still apply to this one event.
    private static void ReportUnattached(Guid id, IExecutorRuntime? runtime, RunConfiguration failed,
        ExtensionDispatchTrackingParticipant? resumed, CodeActivityContext? context, Func<Type, object?>? reload)
    {
        if (failed.Disabled || !failed.Central.FirstFailure()) return;
        if (failed.Central.Rules is { } rules)
            DiagnosticLog.Write(runtime, "SUPER-D037", $"The policy {rules.Stamp.Id} version {rules.Stamp.Version} does not apply to this " +
                "run, because Super could not attach.", TraceEventType.Warning);
        try
        {
            // Extensions of the host, but none that the failed settings already opened.
            var previous = resumed ?? SuperExtensions.TryDispatcherFor(context!, requireReady: false);
            IReadOnlySet<string>? allowed;
            using (new RuntimeScope(runtime, failed, context, reload)) allowed = SuperExtensionsSettings.ReadAllowedExtensionTypes(failed);
            var job = JobInformation.Read(runtime);
            string? directory;
            using (new RuntimeScope(runtime, failed, context, reload)) directory = runtime == null ? null : ProjectDirectory(job);
            CapturePolicy Capture(RunConfiguration run)
            {
                using var scope = new RuntimeScope(runtime, run, context, reload);
                return CapturePolicy.Create(run, runtime == null
                    ? CapturePolicy.SelfHostedProjectDirectory() : directory ?? Environment.CurrentDirectory, runtime);
            }
            var run = failed.Central.Blocks ? failed.ForReport() : failed.ForOperator();
            var policy = Capture(run);
            if (run.Failed) policy = Capture(run = failed.ForOperator());
            using var scope = new RuntimeScope(runtime, run, context, reload);
            var registry = ExtensionDiscovery.Discover(runtime == null ? [] : ExtensionDiscovery.Dependencies(directory), allowed,
                previous is { Initialized: false } ? previous.Extensions : null, run);
            using var dispatcher = ExtensionDispatchTrackingParticipant.ForCode(
                new(new CodeWorkflow("Policy"), 0, null) { Id = ExtensionDispatchTrackingParticipant.CodeRootId }, registry, run);
            dispatcher.Policy = policy;
            dispatcher.Initialize(registry, id, job, runtime, run);
            dispatcher.AnnouncePolicy(run, id, unattached: true);
            run.Health.Sinks.Settle();
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            DiagnosticLog.Write(runtime, "SUPER-D014", "Could not send an event about the policy.", TraceEventType.Warning);
        }
    }

    /// <summary>
    /// Workflow runtime, .NET, OS and Super versions, so a support request needs no repro.
    /// </summary>
    internal static string RuntimeFingerprint()
    {
        try
        {
            var workflow = typeof(Activity).Assembly;
            return $"UiPath.Workflow (System.Activities {workflow.GetName().Version}, {InformationalVersion(workflow)}), " +
                $"{RuntimeInformation.FrameworkDescription}, {RuntimeInformation.OSDescription}, " +
                $"Super.Extensions {InformationalVersion(typeof(SuperAttacher).Assembly)}";
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return "unavailable";
        }
    }

    internal static string InformationalVersion(Assembly assembly)
        => assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "unknown";

    /// <summary>Names of the extensions that want argument values. An extension whose getter throws counts as no.</summary>
    private static List<string> ExtensionsCapturingArguments(IReadOnlyList<IActivityExtension> extensions)
    {
        var names = new List<string>();
        foreach (var extension in extensions)
        {
            try
            {
                if (extension.CapturesArguments)
                {
                    names.Add(SuperExtensions.TryGetName(extension, out var name) ? name! : extension.GetType().FullName!);
                }
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                RunHealth.Warn("SUPER-D005", $"extension {ExtensionDiscovery.ImplementationType(extension).FullName} " +
                    $"threw {ex.GetType().FullName} in {nameof(IActivityExtension.CapturesArguments)}. " +
                    "This extension did not enable argument capture.");
            }
        }
        return names;
    }
}
