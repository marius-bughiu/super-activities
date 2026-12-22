using System.Diagnostics;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

/// <summary>Compatibility API. Host and settings are available only in the current synchronous extension scope.</summary>
[Obsolete("Use ExtensionExecutionContext.Run, SuperExtensions.ContextForRun and SuperExtensions.GetAttachStatus.")]
public static class SuperRuntime
{
    /// <summary>Project settings in the current synchronous extension scope, if available.</summary>
    public static IActivitiesSettingsReader? ProjectSettings => SuperExtensions.CurrentSettings;
    /// <summary>Current executor during activation or callback dispatch, if available.</summary>
    public static IExecutorRuntime? Host => RuntimeScope.Host;
    /// <summary>Latest attachment result recorded in this process.</summary>
    public static SuperAttachStatus? AttachStatus => AttachStatusStore.Last;
    /// <summary>Looks up the most recent retained attachment result for a workflow instance.</summary>
    public static SuperAttachStatus? GetAttachStatus(Guid workflowInstanceId) => SuperExtensions.GetAttachStatus(workflowInstanceId);
    /// <summary>Writes to the current executor when it supports logging.</summary>
    public static void Log(string message, TraceEventType level = TraceEventType.Information) => RuntimeScope.Log(message, level);
    /// <summary>Captures a weak reference to the current job logger for asynchronous use.</summary>
    public static Action<string, TraceEventType> CaptureLogger() => SuperExtensions.CaptureLogger();
}
