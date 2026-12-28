using System.Reflection;
using UiPath.Robot.Activities.Api;

namespace SampleCompany.Observer.Tests;

// Expose only the project directory and an in-memory log to Super Initialize.
public class FakeExecutor : DispatchProxy
{
    private readonly IRunningJobInformation _job = Create<IRunningJobInformation, FakeJob>();
    public List<string> Messages { get; } = new();

    public static FakeExecutor ForProject(string directory)
    {
        var executor = (FakeExecutor)Create<IExecutorRuntime, FakeExecutor>();
        ((FakeJob)executor._job).Directory = directory;
        return executor;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name == nameof(IExecutorRuntime.HasFeature) && args is [string key])
            return key == ExecutorFeatureKeys.RunningJobInformation ||
                   key == ExecutorFeatureKeys.RunningJobInformationV7 ||
                   key == ExecutorFeatureKeys.LogMessage;
        if (method?.Name == "get_" + nameof(IExecutorRuntime.RunningJobInformation)) return _job;
        if (method?.Name == nameof(IExecutorRuntime.LogMessage) && args is [LogMessage message])
            Messages.Add(message.Message);
        return null;
    }
}

public class FakeJob : DispatchProxy
{
    public string? Directory { get; set; }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name == "get_" + nameof(IRunningJobInformation.ProjectDirectory)) return Directory;
        return method?.ReturnType.IsValueType == true ? Activator.CreateInstance(method.ReturnType) : null;
    }
}
