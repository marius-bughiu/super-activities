using System.Activities;

namespace Super.Extensions;

public static partial class SuperExtensions
{
    /// <summary>
    /// Registers the extension dispatcher on a <see cref="WorkflowApplication"/>. Pass the same root
    /// activity the application was created with so the dispatcher can map records to activities.
    /// Each workflow instance gets its own dispatcher, so failure counts start clean on every run.
    /// <paramref name="captureArguments"/> decides whether argument values are captured; a Super Initialize in
    /// the workflow registers the installed extensions but attaches no second dispatcher. The failure threshold
    /// comes from <see cref="SuperRuntime.ProjectSettings"/> when the instance starts; under a Robot runtime the
    /// first Super Initialize applies the run's own.
    /// </summary>
    public static WorkflowApplication UseSuperExtensions(this WorkflowApplication app, Activity root, bool captureArguments = false)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(root);
        app.Extensions.Add(() => new ExtensionDispatchTrackingParticipant(root, captureArguments));
        return app;
    }

    /// <summary>
    /// Registers the extension dispatcher on a <see cref="WorkflowInvoker"/>. Pass the same root
    /// activity the invoker was created with. Each invocation gets its own dispatcher, so failure counts
    /// and disabled extensions never carry over from one run to the next. <paramref name="captureArguments"/>
    /// decides whether argument values are captured; a Super Initialize in the workflow registers the
    /// installed extensions but attaches no second dispatcher. The failure threshold comes from
    /// <see cref="SuperRuntime.ProjectSettings"/> when the instance starts; under a Robot runtime the first
    /// Super Initialize applies the run's own.
    /// </summary>
    public static WorkflowInvoker UseSuperExtensions(this WorkflowInvoker invoker, Activity root, bool captureArguments = false)
    {
        ArgumentNullException.ThrowIfNull(invoker);
        ArgumentNullException.ThrowIfNull(root);
        invoker.Extensions.Add(() => new ExtensionDispatchTrackingParticipant(root, captureArguments));
        return invoker;
    }
}
