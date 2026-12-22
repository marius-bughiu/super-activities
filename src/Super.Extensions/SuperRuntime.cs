using System.Diagnostics;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

/// <summary>Compatibility API. Host and settings are available only in the current synchronous extension scope.</summary>
[Obsolete("Use ExtensionExecutionContext.Run, SuperExtensions.ContextForRun and SuperExtensions.GetAttachStatus.")]
public static class SuperRuntime
{
    public static IActivitiesSettingsReader? ProjectSettings => SuperExtensions.CurrentSettings;
    public static IExecutorRuntime? Host => RuntimeScope.Host;
    public static SuperAttachStatus? AttachStatus => AttachStatusStore.Last;
    public static SuperAttachStatus? GetAttachStatus(Guid workflowInstanceId) => SuperExtensions.GetAttachStatus(workflowInstanceId);
    public static void Log(string message, TraceEventType level = TraceEventType.Information) => RuntimeScope.Log(message, level);
    public static Action<string, TraceEventType> CaptureLogger() => SuperExtensions.CaptureLogger();
}
