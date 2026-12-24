using System.Collections.Concurrent;
using System.Reflection;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.AppInsights.Activities.Tests;

/// <summary>Implements the Robot runtime and job information surfaces used by Super Initialize.</summary>
public class TestRobot : DispatchProxy
{
    public ConcurrentQueue<LogMessage> Log { get; } = new();
    public Func<bool> SupportsLogging { get; set; } = () => true;
    public bool ThrowAfterLogging { get; set; }
    /// <summary>Warnings and errors, except that a Super Initialize of version 1 selects no additional events.</summary>
    internal IEnumerable<LogMessage> Problems => Log.Where(static entry =>
        entry.EventType <= System.Diagnostics.TraceEventType.Warning &&
        !entry.Message.Contains("The workflow profile lacks Faults, Hierarchy for " + typeof(AppInsightsActivityExtension).FullName));
    private IActivitiesSettingsReader? Settings { get; set; }
    private IRunningJobInformation? Job { get; set; }
    private Guid JobId { get; set; }
    private string? Directory { get; set; }
    private string? ProcessName { get; set; }

    /// <summary>Report the details of a published process with this name.</summary>
    internal void Publish(string process) => ((TestRobot)Job!).ProcessName = process;

    public static IExecutorRuntime Create(string? directory = null, IActivitiesSettingsReader? settings = null, Guid jobId = default)
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, TestRobot>();
        var robot = (TestRobot)runtime;
        robot.Settings = settings;
        if (directory != null)
        {
            robot.Job = DispatchProxy.Create<IRunningJobInformation, TestRobot>();
            ((TestRobot)robot.Job).Directory = directory;
            ((TestRobot)robot.Job).JobId = jobId;
        }
        return runtime;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name == nameof(IExecutorRuntime.HasFeature) && args is [string key])
        {
            if (key == ExecutorFeatureKeys.LogMessage) return SupportsLogging();
            if (key == ExecutorFeatureKeys.Settings) return Settings != null;
            return Job != null &&
                (key == ExecutorFeatureKeys.RunningJobInformation || key == ExecutorFeatureKeys.RunningJobInformationV7);
        }

        if (targetMethod?.Name == nameof(IExecutorRuntime.LogMessage) && args is [LogMessage line])
        {
            Log.Enqueue(line);
            if (ThrowAfterLogging) throw new InvalidOperationException("Logger unavailable");
        }

        return targetMethod?.Name switch
        {
            "get_" + nameof(IExecutorRuntime.Settings) => Settings,
            "get_" + nameof(IExecutorRuntime.RunningJobInformation) => Job,
            "get_" + nameof(IRunningJobInformation.JobId) => JobId,
            "get_" + nameof(IRunningJobInformation.ProjectDirectory) => Directory,
            "get_" + nameof(IRunningJobInformation.ProcessName) => ProcessName,
            "get_" + nameof(IRunningJobInformation.ProcessVersion) => ProcessName == null ? null : "1.2.3",
            "get_" + nameof(IRunningJobInformation.WorkflowFilePath) => ProcessName == null ? null : "/projects/orders/Main.xaml",
            _ => null,
        };
    }
}

internal sealed class Settings(Dictionary<string, object> values) : IActivitiesSettingsReader
{
    public bool TryGetValue<T>(string key, out T value)
    {
        if (values.TryGetValue(key, out var raw) && raw is T typed)
        {
            value = typed;
            return true;
        }
        value = default!;
        return false;
    }
}
