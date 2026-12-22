using System.Activities;
using System.Activities.Statements;
using Super.Extensions;
using TraceEventType = System.Diagnostics.TraceEventType;

[assembly: SuperExtension(typeof(Super.RobotProbe.Observer))]

namespace Super.RobotProbe;

/// <summary>Report the numbered Write Line states in the Robot compatibility fixture.</summary>
public sealed class Observer : IActivityExtension
{
    private static readonly Dictionary<string, int> Steps = Enumerable.Range(1, 20)
        .ToDictionary(step => FormattableString.Invariant($"Reference step {step}"), StringComparer.Ordinal);

    private readonly Action<string, TraceEventType> _log = SuperExtensions.CaptureLogger();

    public string Name => "Super.RobotProbe";

    public bool AppliesTo(Activity activity) => activity is WriteLine && Steps.ContainsKey(activity.DisplayName);

    public void OnActivityStarted(ExtensionExecutionContext context) => Report(context);
    public void OnActivityClosed(ExtensionExecutionContext context) => Report(context);

    private void Report(ExtensionExecutionContext context)
    {
        // Emit only the fixture index and typed state. Never copy a workflow name or argument into the log.
        if (context.Settings.ShouldEmit(context.State) && Steps.TryGetValue(context.Activity.Name, out int step))
            _log(FormattableString.Invariant($"SuperProbe step={step} state={context.ActivityState}"),
                TraceEventType.Information);
    }
}
