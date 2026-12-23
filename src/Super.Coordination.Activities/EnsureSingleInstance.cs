using System.Activities;
using System.ComponentModel;
using System.Diagnostics;
using UiPath.Robot.Activities.Api;
using ActivityContext = System.Activities.ActivityContext;

namespace Super.Coordination.Activities;

/// <summary>
/// Runs its body only when no other job of the same process does. Put the whole process in the body,
/// because later activities still run when the body is skipped.
/// </summary>
[DisplayName(Name)]
[Description("Runs its body only when no other job of the same process does.")]
public sealed class EnsureSingleInstance : CoordinationScope
{
    internal const string InstanceKeyDescription = "Optional key shared by the jobs that must not overlap. Empty uses the process name, in all folders and tenants.";
    internal const string WhenRunningDescription = "Exit skips the body and ends successfully. Wait uses the wait timeout. Fail throws at once.";
    internal const string EnteredDescription = "True when the body ran. False when another job was running and this one skipped it.";
    private const string Name = "Ensure Single Instance";

    /// <summary>Creates an Ensure Single Instance activity.</summary>
    public EnsureSingleInstance() => DisplayName = Name;

    /// <summary>Optional key shared by the jobs that must not overlap. Empty uses the process name.</summary>
    [Description(InstanceKeyDescription)]
    public InArgument<string> InstanceKey { get; set; } = new();

    /// <summary>What to do when another job is running. Defaults to Exit.</summary>
    [Description(WhenRunningDescription)]
    public InstanceConflict WhenRunning { get; set; } = InstanceConflict.Exit;

    /// <summary>True when the body ran. False when another job was running and this one skipped it.</summary>
    [Description(EnteredDescription)]
    public OutArgument<bool> Entered { get; set; } = new();

    private protected override (string, string?, int) Identify(NativeActivityContext context)
    {
        if (!Enum.IsDefined(WhenRunning)) throw new ArgumentOutOfRangeException(nameof(WhenRunning));
        Entered.Set(context, false);
        var key = InstanceKey.Get(context);
        return ("instance", string.IsNullOrWhiteSpace(key) ? GetProcessName(context) : key, 1);
    }

    private protected override TimeSpan GetWait(NativeActivityContext context) =>
        WhenRunning == InstanceConflict.Wait ? base.GetWait(context) : TimeSpan.Zero;

    private protected override void OnAcquired(NativeActivityContext context, LeaseRun run)
    {
        Entered.Set(context, true);
        base.OnAcquired(context, run);
    }

    private protected override void OnBusy(NativeActivityContext context, LeaseRun run)
    {
        if (WhenRunning != InstanceConflict.Exit) base.OnBusy(context, run);
        else CoordinationDiagnostics.Log(context, TraceEventType.Information,
            $"{DisplayName} skipped its body, because another job holds {run.Target}.");
    }

    private static string GetProcessName(ActivityContext context)
    {
        string? name = null;
        try
        {
            var runtime = context.GetExtension<IExecutorRuntime>();
            if (runtime?.HasFeature(ExecutorFeatureKeys.RunningJobInformation) == true)
                name = runtime.RunningJobInformation?.ProcessName;
        }
        catch (Exception) { }
        return !string.IsNullOrWhiteSpace(name) ? name
            : throw new InvalidOperationException("The Robot did not report a process name. Set Instance Key.");
    }
}
