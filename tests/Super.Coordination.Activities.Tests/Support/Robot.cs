using System.Diagnostics;
using System.Reflection;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Coordination.Activities.Tests;

/// <summary>Executor API that records the job log and reports a process name.</summary>
public class Robot : DispatchProxy
{
    internal string? ProcessName { get; set; } = "Invoices";
    internal Guid JobId { get; set; } = Guid.Parse("0b9d7e0c-7d0f-4c5e-9a38-0f4b7a3c1d52");
    internal bool Broken { get; set; }

    /// <summary>Value of the project setting with more sensitive names.</summary>
    internal string? SensitiveNames { get; set; }
    internal List<LogMessage> Lines { get; } = [];
    internal IExecutorRuntime Runtime { get; private set; } = null!;

    internal IEnumerable<string> Texts(TraceEventType level) =>
        Lines.Where(line => line.EventType == level).Select(line => line.Message);

    internal static Robot Create()
    {
        var runtime = Create<IExecutorRuntime, Robot>();
        var robot = (Robot)(object)runtime;
        robot.Runtime = runtime;
        return robot;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (Broken) throw new InvalidOperationException("The executor is not available.");
        switch (method?.Name)
        {
            case nameof(IExecutorRuntime.HasFeature):
                return args is [ExecutorFeatureKeys.LogMessage or ExecutorFeatureKeys.RunningJobInformation or ExecutorFeatureKeys.Settings];
            case "get_" + nameof(IExecutorRuntime.Settings):
                return new Settings(SensitiveNames);
            case nameof(IExecutorRuntime.LogMessage):
                lock (Lines) Lines.Add((LogMessage)args![0]!);
                return null;
            case "get_" + nameof(IExecutorRuntime.RunningJobInformation):
                var job = Create<IRunningJobInformation, Information>();
                (((Information)(object)job).ProcessName, ((Information)(object)job).JobId) = (ProcessName, JobId);
                return job;
            default:
                return null;
        }
    }

    private sealed class Settings(string? names) : IActivitiesSettingsReader
    {
        public bool TryGetValue<T>(string key, out T value)
        {
            var found = key == "Super.Extensions.SensitiveNames" && names is T;
            value = found ? (T)(object)names! : default!;
            return found;
        }
    }

    public class Information : DispatchProxy
    {
        internal string? ProcessName { get; set; }
        internal Guid JobId { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_" + nameof(IRunningJobInformation.ProcessName) => ProcessName,
            "get_" + nameof(IRunningJobInformation.JobId) => JobId,
            _ => null
        };
    }
}
