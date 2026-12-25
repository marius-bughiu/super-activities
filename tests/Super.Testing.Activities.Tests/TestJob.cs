using System.Activities;
using System.Activities.Statements;
using System.Reflection;
using Super.Extensions;
using Super.Extensions.Tests;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;

namespace Super.Testing.Activities.Tests;

/// <summary>Runs an activity in its own project folder, with or without a Robot stand-in.</summary>
internal sealed class TestJob : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    private readonly RobotRuntime _runtime = (RobotRuntime)DispatchProxy.Create<IExecutorRuntime, RobotRuntime>();
    internal DirectoryInfo Project { get; } = Directory.CreateTempSubdirectory("super-testing-");
    internal Dictionary<string, object> Settings { get; } = [];
    internal IExecutorRuntime Runtime => (IExecutorRuntime)(object)_runtime;
    internal IReadOnlyList<string> Messages => _runtime.Messages;
    internal IEnumerable<string> Warnings => _runtime.Entries.Where(entry => entry.Level == System.Diagnostics.TraceEventType.Warning)
        .Select(entry => entry.Message);

    /// <param name="starter">The value of InitiatedBy. Studio runs its tests with "Studio".</param>
    /// <param name="testProfile">The project's switch.</param>
    internal TestJob(string starter = "Studio", bool testProfile = false)
    {
        var information = DispatchProxy.Create<IRunningJobInformation, Information>();
        ((Information)(object)information).Values = new()
        {
            [nameof(information.ProjectDirectory)] = Project.FullName,
            [nameof(information.InitiatedBy)] = starter
        };
        _runtime.JobInformation = information;
        _runtime.Settings = new Reader(Settings);
        if (testProfile) Settings[SuperExtensionsSettingKeys.TestProfile] = true;
    }

    internal IDictionary<string, object> Run(Activity activity, IDictionary<string, object>? inputs = null,
        params IActivityExtension[] extensions)
    {
        var invoker = new WorkflowInvoker(activity);
        if (extensions.Length > 0)
            invoker.UseSuperExtensions(activity, extensions, projectSettings: new RunConfiguration(_runtime.Settings, Runtime));
        invoker.Extensions.Add(Runtime);
        return inputs == null ? invoker.Invoke(Limit) : invoker.Invoke(inputs, Limit);
    }

    /// <summary>Runs a step and keeps its exception.</summary>
    internal static TryCatch Catch(Activity step, List<Exception> caught)
    {
        var error = new DelegateInArgument<Exception>();
        return new()
        {
            Try = step,
            Catches =
            {
                new Catch<Exception>
                {
                    Action = new ActivityAction<Exception>
                    {
                        Argument = error,
                        Handler = new AddToCollection<Exception>
                        {
                            Collection = new InArgument<ICollection<Exception>>(_ => caught), Item = error
                        }
                    }
                }
            }
        };
    }

    public void Dispose() => Project.Delete(recursive: true);

    private sealed class Reader(Dictionary<string, object> values) : IActivitiesSettingsReader
    {
        public bool TryGetValue<T>(string key, out T value)
        {
            bool found = values.TryGetValue(key, out var stored) & stored is T;
            value = found ? (T)stored! : default!;
            return found;
        }
    }

    public class RobotRuntime : RecordingExecutorRuntime
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            args is [ExecutorFeatureKeys.RunningJobInformationV2] ? true : base.Invoke(method, args);
    }

    public class Information : DispatchProxy
    {
        internal Dictionary<string, object> Values { get; set; } = [];
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            Values.TryGetValue(method!.Name["get_".Length..], out var value) ? value
                : method.ReturnType.IsValueType ? Activator.CreateInstance(method.ReturnType) : null;
    }
}
