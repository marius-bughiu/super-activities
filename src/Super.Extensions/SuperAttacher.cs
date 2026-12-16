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

            step = "discover extensions";
            ExtensionDiscovery.RegisterDiscovered();

            step = "attach the dispatcher";
            SuperExtensions.AttachCore(context, CaptureArgumentsRequested(), settings);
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

    /// <summary>Whether any extension wants argument values. An extension whose getter throws counts as no.</summary>
    private static bool CaptureArgumentsRequested()
    {
        bool capture = false;
        foreach (var extension in SuperExtensions.All)
        {
            try
            {
                capture |= extension.CapturesArguments;
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
            {
                SuperExtensions.LogFailureOnce(extension, nameof(IActivityExtension.CapturesArguments), ex, "argument capture is not turned on for it");
            }
        }
        return capture;
    }
}
