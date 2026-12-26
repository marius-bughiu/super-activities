using System.Security;
using UiPath.Robot.Activities.Api;

namespace Super.Extensions;

/// <summary>
/// Reports runs, scopes, steps and business events from C# code to the same extensions as an activity workflow.
/// Every method uses the current run and does nothing but run your code when there is none.
/// </summary>
/// <remarks>
/// The current run follows the calling code, including awaited and parallel work. Code that no run reached uses
/// the only open run of the process. When the run is not certain, nothing is reported. This is so with several
/// open runs, and in a step while a run that it started is still open. Call the <see cref="CodedRun"/> itself then.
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

    /// <summary>The run that this code belongs to, or null. Also null for a run that is disabled or could not attach.</summary>
    public static CodedRun? Run
    {
        get
        {
            CodedRun? run;
            if (Ambient.Value is { } current)
            {
                // Late work of a finished run belongs to its caller at most, never to an unrelated run. A frame
                // with an open nested run can be the caller, or the nested run in a host that lost its value.
                run = Alive(current) is { Nested: 0 } frame ? frame.Run : null;
            }
            else
            {
                lock (Open) run = Open.Count == 1 ? Open.First() : null;
            }
            return run is { Attached: true } ? run : null;
        }
    }

    /// <summary>The frame itself, or the closest one around it whose run is still open.</summary>
    internal static CodedRun.Frame? Alive(CodedRun.Frame? frame)
    {
        while (frame is { Run.Ended: true }) frame = frame.Outer;
        return frame;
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
    /// <param name="traceParent">
    /// W3C trace context of the caller, such as the header of a request. By default the environment variable
    /// TRACEPARENT of the job applies.
    /// </param>
    /// <param name="traceState">The caller's <c>tracestate</c>, if any.</param>
    /// <param name="extensions">
    /// Extensions that this run uses in addition to those of the project. Without a Robot there is no project to
    /// search, so only these receive events. The caller owns them, can pass them to several runs and disposes of
    /// them after the last one.
    /// </param>
    /// <exception cref="SuperAttachException">
    /// The attach failed and the project setting "Fail the job if Super can't attach" is on.
    /// </exception>
    public static CodedRun Begin(string name, IExecutorRuntime? runtime = null, Guid? workflowInstanceId = null,
        Dictionary<string, string>? configuration = null, Dictionary<string, SecureString>? credentials = null,
        string? traceParent = null, string? traceState = null, IEnumerable<IActivityExtension>? extensions = null) =>
        CodedRun.Begin(name, runtime, workflowInstanceId, configuration, credentials, new(traceParent, traceState), extensions);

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

    /// <inheritdoc cref="CodedRun.RecordMetric"/>
    public static bool RecordMetric(string name, double value, string? unit = null,
        MetricInstrument instrument = MetricInstrument.Histogram, IReadOnlyDictionary<string, object?>? attributes = null) =>
        Target.RecordMetric(name, value, unit, instrument, attributes);

    /// <inheritdoc cref="CodedRun.IncrementCounter"/>
    public static bool IncrementCounter(string name, double increment = 1, string? unit = null,
        IReadOnlyDictionary<string, object?>? attributes = null) => Target.IncrementCounter(name, increment, unit, attributes);

    /// <inheritdoc cref="CodedRun.TryRecordAiCall"/>
    public static bool TryRecordAiCall(AiCall call) => Target.TryRecordAiCall(call);

    // Runs that could not attach count too. Otherwise their code would report to another run.
    internal static void Enter(CodedRun run, CodedRun.Frame? caller)
    {
        lock (Open)
        {
            Open.Add(run);
            if (caller != null) caller.Nested++;
        }
    }

    internal static void Leave(CodedRun run, CodedRun.Frame? caller)
    {
        lock (Open)
            if (Open.Remove(run) && caller != null) caller.Nested--;
    }
}
