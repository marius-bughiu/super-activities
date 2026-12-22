using System.Collections.Concurrent;
using System.Reflection;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.AppInsights.Activities.Tests;

/// <summary>Implements the Robot runtime and job information surfaces used by Super Initialize.</summary>
public class TestRobot : DispatchProxy
{
    public ConcurrentQueue<LogMessage> Log { get; } = new();
    private IActivitiesSettingsReader? Settings { get; set; }
    private IRunningJobInformation? Job { get; set; }
    private string? Directory { get; set; }

    public static IExecutorRuntime Create(string? directory = null, IActivitiesSettingsReader? settings = null)
    {
        var runtime = DispatchProxy.Create<IExecutorRuntime, TestRobot>();
        var robot = (TestRobot)runtime;
        robot.Settings = settings;
        if (directory != null)
        {
            robot.Job = DispatchProxy.Create<IRunningJobInformation, TestRobot>();
            ((TestRobot)robot.Job).Directory = directory;
        }
        return runtime;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name == nameof(IExecutorRuntime.LogMessage) && args is [LogMessage line])
            Log.Enqueue(line);

        return targetMethod?.Name switch
        {
            "get_" + nameof(IExecutorRuntime.Settings) => Settings,
            "get_" + nameof(IExecutorRuntime.RunningJobInformation) => Job,
            "get_" + nameof(IRunningJobInformation.ProjectDirectory) => Directory,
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
