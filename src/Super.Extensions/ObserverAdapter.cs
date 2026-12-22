using System.Activities;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace Super.Extensions;

public static partial class SuperExtensions
{
    /// <summary>
    /// Adapt an observer for UseSuperExtensions. The caller retains ownership and must dispose
    /// the observer after the run. Implementations of both interfaces use the legacy callbacks.
    /// </summary>
    [Experimental("SUPEREXP001")]
    public static IActivityExtension Adapt(IActivityObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        return observer as IActivityExtension ?? new ObserverAdapter(observer);
    }
}

#pragma warning disable SUPEREXP001
// The dispatcher owns timing, capture policy, error isolation and subscription delivery for
// both models. Translate only selected events here, without retaining live workflow values.
internal sealed class ObserverAdapter(IActivityObserver observer)
    : IStaticActivityFilter, IWorkflowEventExtension, IDisposable
{
    private static readonly IReadOnlyDictionary<string, string> Empty =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>());
    private readonly ObserverCapabilities _capabilities = observer.Capabilities;
    internal int Order { get; } = observer.Order;
    internal IActivityObserver Observer => observer;
    public string Name { get; } = observer.Name;
    private bool Activities => (_capabilities & ObserverCapabilities.Activities) != 0;
    private bool Hierarchy => Activities && (_capabilities & ObserverCapabilities.Hierarchy) != 0;
    public bool CapturesArguments => Activities && (_capabilities & ObserverCapabilities.Arguments) != 0;
    public WorkflowEvents Subscriptions =>
        ((_capabilities & ObserverCapabilities.Lifecycle) != 0 ? WorkflowEvents.Lifecycle : 0) |
        (Hierarchy ? WorkflowEvents.Hierarchy : 0);

    public bool AppliesTo(Activity activity) => Activities;

    public void OnActivityStarted(ExtensionExecutionContext context)
    {
        if (context.Settings.ShouldEmit(context.State)) observer.OnActivityStarted(Snapshot(context));
    }

    public void OnActivityClosed(ExtensionExecutionContext context)
    {
        if (context.Settings.ShouldEmit(context.State)) observer.OnActivityClosed(Snapshot(context));
    }

    private ActivityObservation Snapshot(ExtensionExecutionContext context)
    {
        var activity = context.Activity;
        var arguments = Empty;
        if (CapturesArguments && context.Arguments.Count != 0)
        {
            var values = new Dictionary<string, string>(context.Arguments.Count, StringComparer.Ordinal);
            foreach (var (key, value) in context.Arguments)
                values.Add(key, context.Redaction.Format(value));
            arguments = new ReadOnlyDictionary<string, string>(values);
        }
        return new(context.Run, context.EventTime, context.RecordNumber,
            activity.Id, activity.InstanceId, activity.TypeName, activity.Name, context.ActivityState,
            context.State, context.IsRoot, context.Duration, Hierarchy ? context.ParentInstanceId : null,
            Hierarchy ? context.Depth : null, context.Settings.Milestone, arguments);
    }

    public void OnRunStarted(WorkflowEvent context) => Report(context, RunStage.Started);
    public void OnPersisted(WorkflowEvent context) => Report(context, RunStage.Persisted);
    public void OnUnloaded(WorkflowEvent context) => Report(context, RunStage.Unloaded);
    public void OnResumed(WorkflowEvent context) => Report(context, RunStage.Resumed);
    public void OnRunCompleted(RunCompletedEvent context) => Report(context, RunStage.Completed, context.Outcome);

    private void Report(WorkflowEvent context, RunStage stage, RunOutcome? outcome = null) =>
        observer.OnRun(new(context.Run, context.EventTime, context.RecordNumber, stage, outcome));

    public void Dispose() => (observer as IDisposable)?.Dispose();
}
#pragma warning restore SUPEREXP001
