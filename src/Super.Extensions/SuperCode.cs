using System.Security;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

/// <summary>
/// Reports runs, scopes, steps and business events from C# code to the same extensions as an activity workflow.
/// Every method uses the current run and does nothing but run your code when there is none.
/// </summary>
/// <remarks>
/// The current run follows the calling code, including awaited and parallel work. If a host does not carry it
/// over, the only open run of the process is used. With several open runs call the <see cref="CodedRun"/> itself.
/// </remarks>
public static class SuperCode
{
    private static readonly AsyncLocal<CodedRun.Frame?> Ambient = new();
    private static readonly HashSet<CodedRun> Open = new();

    internal static CodedRun.Frame? Current
    {
        get => Ambient.Value;
        set => Ambient.Value = value;
    }

    /// <summary>The run that this code belongs to, or null.</summary>
    public static CodedRun? Run
    {
        get
        {
            if (Ambient.Value?.Run is { Ended: false } run) return run;
            lock (Open) return Open.Count == 1 ? Open.First() : null;
        }
    }

    private static CodedRun Target => Run ?? CodedRun.None;

    /// <summary>
    /// Load the project's extensions and report the start of a run. Call <see cref="CodedRun.Complete"/> on every
    /// path. A coded workflow calls both from <c>IBeforeAfterRun</c>.
    /// </summary>
    /// <param name="name">Display name of the run, such as the workflow file. Leave out sensitive data.</param>
    /// <param name="runtime">The Robot executor, which supplies project settings, job information and the log.</param>
    /// <param name="workflowInstanceId">ID of the hosting workflow instance. A new one by default.</param>
    /// <param name="configuration">Optional settings, with the keys and precedence of Super Initialize.</param>
    /// <param name="credentials">Optional credentials, keyed by setting or asset name.</param>
    /// <exception cref="SuperAttachException">
    /// The attach failed and the project setting "Fail the job if Super can't attach" is on.
    /// </exception>
    public static CodedRun Begin(string name, IExecutorRuntime? runtime = null, Guid? workflowInstanceId = null,
        Dictionary<string, string>? configuration = null, Dictionary<string, SecureString>? credentials = null) =>
        CodedRun.Begin(name, runtime, workflowInstanceId, configuration, credentials);

    /// <summary>Group the steps up to the disposal of the result, like a Super Scope.</summary>
    public static IDisposable Scope(string name) => Target.Scope(name);

    /// <summary>Run the action and report its start, duration and outcome. An exception reaches the caller unchanged.</summary>
    public static void Step(string name, Action action) => Target.Step(name, action);

    /// <inheritdoc cref="Step(string, Action)"/>
    public static T Step<T>(string name, Func<T> action) => Target.Step(name, action);

    /// <inheritdoc cref="Step(string, Action)"/>
    public static Task Step(string name, Func<Task> action) => Target.Step(name, action);

    /// <inheritdoc cref="Step(string, Action)"/>
    public static Task<T> Step<T>(string name, Func<Task<T>> action) => Target.Step(name, action);

    /// <inheritdoc cref="CodedRun.Track"/>
    public static bool Track(string name, IReadOnlyDictionary<string, object?>? properties = null) =>
        Target.Track(name, properties);

    internal static void Enter(CodedRun run)
    {
        lock (Open) Open.Add(run);
    }

    internal static void Leave(CodedRun run)
    {
        lock (Open) Open.Remove(run);
    }
}
