using System.Activities;
using TraceEventType = System.Diagnostics.TraceEventType;
using System.Reflection;
using System.Runtime.InteropServices;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

/// <summary>
/// What <see cref="SuperInitialize"/> does: bind to the Robot runtime, discover the installed extensions
/// and attach the dispatcher. A failure in any step is contained here. The outcome goes to
/// <see cref="SuperRuntime.AttachStatus"/>, a failure is logged once, and the caller fails the job only
/// when this run's project settings ask for it.
/// </summary>
internal static class SuperAttacher
{
    /// <summary>
    /// The running process's project folder, whose <c>project.json</c> holds <c>excludedLoggedData</c>: from the
    /// Robot's job information, which names the process's folder also when Super Initialize runs inside a library,
    /// else the current directory, which the Robot sets to the project folder.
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
            // Not offered by this Robot: try the workflow extension, then the current directory.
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
            // Not offered either: fall back to the current directory.
        }
        return Environment.CurrentDirectory;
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
        try
        {
            runtime = context.GetExtension<IExecutorRuntime>();
            SuperRuntime.Host = runtime;
            if (runtime is null)
            {
                // Self-hosted: the host sets SuperRuntime.ProjectSettings itself, if it has settings.
                settings = SuperRuntime.ProjectSettings;
            }
            else
            {
                // Under a Robot this run's settings come from its runtime. None means defaults, never the
                // settings of an earlier run in the same process.
                settings = runtime.Settings;
                if (settings is not null)
                {
                    SuperRuntime.ProjectSettings = settings;
                }
            }

            // Every Super Initialize runs discovery: one that runs again in the same workflow (REFramework's
            // Init state, a loop, an invoked entry point) picks up extensions whose package loaded since. Discovery
            // only scans assemblies it hasn't scanned yet, so a repeat costs little and creates nothing twice.
            step = "discover extensions";
            ExtensionDiscovery.RegisterDiscovered();

            step = "attach the dispatcher";
            var capturing = ExtensionsCapturingArguments();
            var (outcome, record) = SuperExtensions.AttachCore(context, capturing.Count > 0, settings);
            if (outcome == AttachOutcome.RegisteredByHost)
            {
                SuperRuntime.LogTo(
                    runtime ?? SuperRuntime.Host,
                    "the host registered the Super dispatcher itself (UseSuperExtensions), so Super Initialize registered the installed extensions and attached no second dispatcher.",
                    TraceEventType.Verbose);
            }
            else if (outcome == AttachOutcome.AlreadyAttached && record.FirstRepeat())
            {
                // Another dispatcher would repeat every event.
                SuperRuntime.LogTo(
                    runtime ?? SuperRuntime.Host,
                    "Super Initialize ran again in this workflow. The dispatcher is already attached, so this and any later Super Initialize in this run attach no second one; they only register extensions whose package loaded since.",
                    TraceEventType.Verbose);
            }

            // The first Super Initialize in an instance applies the run's failure threshold to its dispatcher,
            // however it was attached: the host built its own (UseSuperExtensions) before the run's settings were
            // known, and AttachToCurrentWorkflow had only the process-wide ones. Self-hosted, the settings are the
            // process-wide ones the dispatcher started with, so there is nothing to apply.
            if (runtime is not null && record.FirstRunSettings())
            {
                record.Dispatcher.Failures.Threshold = SuperExtensionsSettings.ReadFailureThreshold(settings);
                record.Dispatcher.Policy = CapturePolicy.Create(settings, ProjectDirectory(context, runtime));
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
                        : "It was attached before they asked: by AttachToCurrentWorkflow without captureArguments, or before their package loaded."),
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
    private static List<string> ExtensionsCapturingArguments()
    {
        var names = new List<string>();
        foreach (var extension in SuperExtensions.All)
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
