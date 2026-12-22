using System.Activities;
using TraceEventType = System.Diagnostics.TraceEventType;
using System.Reflection;
using System.Runtime.InteropServices;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

/// <summary>
/// What <see cref="SuperInitialize"/> does: bind to the Robot runtime, discover the project's declared extensions
/// and attach the dispatcher. A failure in any step is contained here. The outcome goes to
/// <see cref="SuperRuntime.AttachStatus"/>, a failure is logged once, and the caller fails the job only
/// when this run's project settings ask for it.
/// </summary>
internal static class SuperAttacher
{
    /// <summary>
    /// The running process's project folder, whose <c>project.json</c> holds <c>excludedLoggedData</c>: from the
    /// Robot's job information, which names the process's folder also when Super Initialize runs inside a library,
    /// otherwise null. Never use the working directory to authorize extension loading.
    /// </summary>
    private static string? ProjectDirectory(CodeActivityContext context, IExecutorRuntime runtime)
    {
        try
        {
            if (runtime.RunningJobInformation?.ProjectDirectory is { Length: > 0 } directory)
            {
                return directory;
            }
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            // Not offered by this Robot: try the workflow extension, if available.
        }

        try
        {
            if (context.GetExtension<IRunningJobInformation>()?.ProjectDirectory is { Length: > 0 } directory)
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
    public static (SuperAttachStatus Status, Exception? Error, bool FailJob) Attach(CodeActivityContext context)
    {
        string step = "read the Robot runtime";
        SuperAttachStatus status;
        Exception? error = null;
        IActivitiesSettingsReader? settings = null;
        IExecutorRuntime? runtime = null;
        ExtensionRegistry? pending = null;
        try
        {
            runtime = context.GetExtension<IExecutorRuntime>();
            SuperRuntime.Host = runtime;
            settings = runtime == null
                ? context.GetExtension<ExtensionDispatchTrackingParticipant>()?.HostSettings
                : runtime.Settings;
            SuperRuntime.ProjectSettings = settings;

            step = "attach the dispatcher";
            var previous = SuperExtensions.DispatcherFor(context);
            string? directory = null;
            if (previous?.Initialized != true)
            {
                step = "discover extensions";
                directory = runtime == null ? null : ProjectDirectory(context, runtime);
                pending = SuperRuntime.DuringActivation(runtime, settings, () =>
                    ExtensionDiscovery.Discover(
                        runtime == null ? Array.Empty<Assembly>() : ExtensionDiscovery.Dependencies(directory),
                        SuperExtensionsSettings.ReadAllowedExtensionTypes(settings),
                        previous?.Extensions));
            }

            step = "attach the dispatcher";
            var capturing = ExtensionsCapturingArguments(pending ?? previous!.Extensions);
            var (outcome, record) = SuperExtensions.AttachCore(context, capturing.Count > 0, settings);
            if (pending != null)
            {
                record.Dispatcher.Initialize(pending);
                pending = null;
                var extensions = record.Dispatcher.Extensions;
                var inventory = extensions.Count == 0 ? "none" : string.Join(", ", extensions.Select(ExtensionDiscovery.Describe));
                SuperRuntime.LogTo(runtime, $"extension inventory: {inventory}");
            }
            if (outcome == AttachOutcome.RegisteredByHost)
            {
                SuperRuntime.LogTo(
                    runtime ?? SuperRuntime.Host,
                    "the host registered the Super dispatcher itself (UseSuperExtensions), so Super Initialize attached no second dispatcher.",
                    TraceEventType.Verbose);
            }
            else if (outcome == AttachOutcome.AlreadyAttached && record.FirstRepeat())
            {
                // Another dispatcher would repeat every event.
                SuperRuntime.LogTo(
                    runtime ?? SuperRuntime.Host,
                    "Super Initialize ran again in this workflow. The dispatcher is already attached, so this and any later Super Initialize in this run keep the same extensions and attach no second one.",
                    TraceEventType.Verbose);
            }

            // The first Super Initialize in an instance applies the run's failure threshold to its dispatcher,
            // however it was attached: the host built its own (UseSuperExtensions) before the run's settings were
            // known, and AttachToCurrentWorkflow had only defaults. Self-hosted dispatchers
            // already have their own settings.
            if (runtime is not null && record.FirstRunSettings())
            {
                record.Dispatcher.Failures.Threshold = SuperExtensionsSettings.ReadFailureThreshold(settings);
                record.Dispatcher.Policy = CapturePolicy.Create(settings, directory ?? Environment.CurrentDirectory, runtime);
                SuperRuntime.LogTo(runtime, $"Super attached on {RuntimeFingerprint()}.");
            }

            // CoreWF reads a dispatcher's tracking profile once, so one attached without argument capture
            // can't start capturing later.
            if (capturing.Count > 0 && !record.Dispatcher.CapturesArguments && record.FirstCaptureWarning())
            {
                SuperRuntime.LogTo(
                    runtime ?? SuperRuntime.Host,
                    $"extension(s) {string.Join(", ", capturing.Select(n => $"'{n}'"))} ask for argument values, but the dispatcher attached to this workflow does not capture them, so they receive none. " +
                    (record.HostRegistered
                        ? "Pass captureArguments: true to UseSuperExtensions."
                        : "It was attached before they asked: by AttachToCurrentWorkflow without captureArguments, or by the host."),
                    TraceEventType.Warning);
            }

            status = new SuperAttachStatus(SuperAttachState.Attached);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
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
            pending?.ReleaseOwned();
        }

        bool failJob = status.State == SuperAttachState.Failed && SuperExtensionsSettings.ReadFailJobOnAttachFailure(settings);
        SuperRuntime.AttachStatus = status;
        AttachStatusStore.Set(context.WorkflowInstanceId, status);
        if (status.State == SuperAttachState.Failed)
        {
            // Through this run's runtime: SuperRuntime.Host belongs to whichever workflow bound last.
            SuperRuntime.LogTo(
                runtime ?? SuperRuntime.Host,
                failJob
                    ? $"could not attach to this workflow. Could not {status.Step}: {status.Reason} " +
                      "Super Initialize throws, because Project Settings > Super Extensions > Fail the job if Super can't attach is on."
                    : $"could not attach to this workflow, so it runs without extensions. Could not {status.Step}: {status.Reason} " +
                      "To stop the job instead, turn on Project Settings > Super Extensions > Fail the job if Super can't attach.",
                TraceEventType.Warning);
        }
        return (status, error, failJob);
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

    private static string InformationalVersion(Assembly assembly)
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
                SuperExtensions.LogFailureOnce(extension, nameof(IActivityExtension.CapturesArguments), ex, "argument capture is not turned on for it");
            }
        }
        return names;
    }
}
