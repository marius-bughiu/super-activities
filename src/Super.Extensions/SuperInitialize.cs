using System.Activities;
using System.ComponentModel;

namespace Super.Extensions;

/// <summary>
/// Place this as the first activity in your process's Main. At runtime it captures the project settings,
/// auto-registers all installed extensions, and attaches the dispatcher to the live executor — so every
/// subsequent activity is reported to those extensions, even under the UiPath Robot (which never calls
/// our wire-up). One activity in Main covers the whole run, including non-isolated invoked workflows.
/// A workflow instance gets one dispatcher: once Super Initialize has attached, running it again in the
/// same instance (REFramework's Init state, a loop) attaches no second one, so no event is repeated; it only
/// registers extensions whose package loaded since. After a failed attach, the next one tries again. A
/// workflow that runs as its own instance (a nested WorkflowInvoker, for example) gets its own dispatcher.
/// </summary>
[DisplayName(DefaultDisplayName)]
[Description(MagicLabel)]
public sealed class SuperInitialize : CodeActivity
{
    internal const string DefaultDisplayName = "Super Initialize";

    /// <summary>The witty bit shown on the activity card / tooltip.</summary>
    public const string MagicLabel = "Step right up — this is where the magic starts.";

    public SuperInitialize()
    {
        DisplayName = DefaultDisplayName;
    }

    /// <remarks>
    /// Attaching relies on CoreWF internals that a Robot update can change. If it fails, the workflow
    /// continues without extensions and one warning is logged, unless the project setting "Fail the job if
    /// Super can't attach" is on: then this throws a <see cref="SuperAttachException"/>, which a Try Catch
    /// around Super Initialize can handle. The outcome is kept in <see cref="SuperRuntime.AttachStatus"/>.
    /// </remarks>
    protected override void Execute(CodeActivityContext context)
    {
        var (status, error, failJob) = SuperAttacher.Attach(context);
        if (failJob)
        {
            throw new SuperAttachException(
                status.Step ?? "attach",
                status.Member,
                $"Super could not attach to this workflow. Could not {status.Step}: {status.Reason}",
                error);
        }
    }
}
