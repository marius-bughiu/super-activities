using System.Activities;
using TraceEventType = System.Diagnostics.TraceEventType;
using System.Reflection;
using System.Runtime.InteropServices;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

/// <summary>
/// What <see cref="SuperInitialize"/> does: bind to the Robot runtime, discover the installed extensions
/// and attach the dispatcher. A failure in any step is contained here. The outcome goes to
/// <see cref="SuperRuntime.AttachStatus"/>, anything but a clean attach is logged once, and the caller
/// decides whether to fail the job.
/// </summary>
internal static class SuperAttacher
{
    public static (SuperAttachStatus Status, Exception? Error) Attach(CodeActivityContext context)
    {
        string step = "read the Robot runtime";
        SuperAttachStatus status;
        Exception? error = null;
        try
        {
            var runtime = context.GetExtension<IExecutorRuntime>();
            SuperRuntime.Host = runtime;
            if (runtime?.Settings is not null)
            {
                SuperRuntime.ProjectSettings = runtime.Settings;
            }

            step = "discover extensions";
            ExtensionDiscovery.RegisterDiscovered();

            step = "attach the dispatcher";
            string? degraded = SuperExtensions.AttachCore(context, CaptureArgumentsRequested());
            status = degraded is null
                ? new SuperAttachStatus(SuperAttachState.Attached)
                : new SuperAttachStatus(SuperAttachState.Degraded, step, "WorkflowInstance.HasTrackingParticipant", $"{degraded} Runtime: {RuntimeFingerprint()}.");
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            error = ex;
            var attach = ex as SuperAttachException;
            status = new SuperAttachStatus(
                SuperAttachState.Failed,
                attach?.Step ?? step,
                attach?.Member,
                $"{(attach is not null ? SafeMessage(attach) : $"{ex.GetType().FullName}: {SafeMessage(ex)}")} Runtime: {RuntimeFingerprint()}.");
        }

        SuperRuntime.AttachStatus = status;
        switch (status.State)
        {
            case SuperAttachState.Failed:
                SuperRuntime.Log(
                    $"could not attach to this workflow, so it runs without extensions. Could not {status.Step}: {status.Reason} " +
                    "To stop the job instead, turn on Project Settings > Super Extensions > Fail the job if Super can't attach.",
                    TraceEventType.Warning);
                break;
            case SuperAttachState.Degraded:
                SuperRuntime.Log($"attached, but {status.Reason}", TraceEventType.Warning);
                break;
        }
        return (status, error);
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

    private static string SafeMessage(Exception exception)
    {
        try
        {
            return exception.Message;
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            return "(message unavailable)";
        }
    }
}
