using System.Activities;
using System.Reflection;
using System.Text.Json;
using Super.Extensions;
using Super.Extensions.Tests;
using UiPath.Activities.Api.Base;
using UiPath.Robot.Activities.Api;
using Xunit;

namespace Super.Siem.Activities.Tests;

/// <summary>A Robot stand-in. Its project depends on this package alone and the operator's settings come from the environment.</summary>
internal sealed class RobotJob : IDisposable
{
    private readonly DirectoryInfo _root = SecurityFileTests.TemporaryFolder();
    private readonly IExecutorRuntime _runtime;
    internal Guid Id { get; } = Guid.NewGuid();
    internal DirectoryInfo Output => new(Path.Combine(_root.FullName, "events"));
    internal JsonElement[] Records => Output.Exists ? SecurityTestData.Read(Output) : [];
    internal List<string> Messages => ((RecordingExecutorRuntime)_runtime).Messages;
    /// <summary>Called with each message before it counts.</summary>
    internal Action<string> Logging { set => ((RecordingExecutorRuntime)_runtime).Logging = value; }
    internal Dictionary<string, string> ProjectSettings { get; } = [];
    internal Dictionary<string, string> Assets { get; } = [];

    internal RobotJob(RecordingExecutorRuntime? runtime = null)
    {
        _runtime = (IExecutorRuntime?)(object?)runtime ?? DispatchProxy.Create<IExecutorRuntime, RecordingExecutorRuntime>();
        SuperExtensions.Clear();
        var project = _root.CreateSubdirectory("project");
        File.WriteAllText(Path.Combine(project.FullName, "project.json"), """{"dependencies":{"M.Super.Siem.Activities":"[1.0.0]"}}""");
        var information = DispatchProxy.Create<IRunningJobInformation, Information>();
        ((Information)(object)information).Values = new()
        {
            [nameof(information.JobId)] = Id,
            [nameof(information.ProcessName)] = "Sample process",
            [nameof(information.ProcessVersion)] = "1.2.3",
            [nameof(information.ProjectDirectory)] = project.FullName
        };
        ((RecordingExecutorRuntime)_runtime).JobInformation = information;
        ((RecordingExecutorRuntime)_runtime).Settings = new Reader(ProjectSettings, Assets);
        Set("ENABLED", "true");
        Set("FILE_DIRECTORY", Output.FullName);
    }

    internal static void Set(string name, string? value) => Environment.SetEnvironmentVariable("SUPER_SIEM_" + name, value);

    /// <summary>Run with the extensions of the project's packages or with these ones.</summary>
    internal Exception? Run(Activity root, params IActivityExtension[] extensions) => Invoke(root, [], extensions);

    internal Exception? Invoke(Activity root, Dictionary<string, object> arguments, params IActivityExtension[] extensions)
    {
        var invoker = new WorkflowInvoker(root);
        if (extensions.Length > 0) invoker.UseSuperExtensions(root, extensions, projectSettings: new RunConfiguration(runtime: _runtime));
        invoker.Extensions.Add(_runtime);
        return Record.Exception(() => invoker.Invoke(arguments, SecurityTestData.Limit));
    }

    public void Dispose()
    {
        SecurityTestData.ClearOperatorSettings();
        _root.Delete(recursive: true);
    }

#pragma warning disable SUPEREXP001 // Supply assets as a Robot host can.
    internal sealed class Reader(Dictionary<string, string> values, Dictionary<string, string> assets)
        : IActivitiesSettingsReader, IConfigurationAssetProvider
    {
        public string? GetValue(string name) => assets.GetValueOrDefault(name);

        public bool TryGetValue<T>(string key, out T value)
        {
            bool found = values.TryGetValue(key, out var text) & text is T;
            value = found ? (T)(object)text! : default!;
            return found;
        }
    }
#pragma warning restore SUPEREXP001

    public class Information : DispatchProxy
    {
        internal Dictionary<string, object> Values { get; set; } = [];

        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            Values.TryGetValue(method!.Name["get_".Length..], out var value) ? value
                : method.ReturnType.IsValueType ? Activator.CreateInstance(method.ReturnType) : null;
    }
}
