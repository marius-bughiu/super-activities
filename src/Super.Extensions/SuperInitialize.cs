using System.Activities;
using System.ComponentModel;

namespace Super.Extensions;

/// <summary>
/// Place first in the main workflow to read project settings, select declared extensions and
/// attach a tracking dispatcher. It observes records delivered for activities it can match in
/// this instance. Invoked, isolated, persisted and coded workflows have unverified coverage.
/// Repeating Super Initialize keeps the original dispatcher and registry after a successful
/// attach. After a failed attach the next call retries. Separate instances need their own dispatcher.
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

    /// <summary>Optional Robot name supplied by this workflow for its extensions.</summary>
    public InArgument<string>? RobotName { get; set; }

    /// <summary>Optional folder name supplied by this workflow for its extensions.</summary>
    public InArgument<string>? FolderName { get; set; }

    /// <summary>Optional tenant name supplied by this workflow for its extensions.</summary>
    public InArgument<string>? TenantName { get; set; }

    /// <summary>Optional organization ID supplied by this workflow for its extensions.</summary>
    public InArgument<string>? OrganizationId { get; set; }

    /// <remarks>
    /// Attaching relies on CoreWF internals that a Robot update can change. If it fails, the workflow
    /// continues without extensions and one warning is logged, unless the project setting "Fail the job if
    /// Super can't attach" is on: then this throws a <see cref="SuperAttachException"/>, which a Try Catch
    /// around Super Initialize can handle. The outcome is kept in <see cref="SuperExtensions.GetAttachStatus"/>.
    /// </remarks>
    protected override void Execute(CodeActivityContext context)
    {
        static string? Read(CodeActivityContext ctx, InArgument<string>? argument)
        {
            var value = argument?.Get(ctx);
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        var labels = new RunLabels(Read(context, RobotName), Read(context, FolderName),
            Read(context, TenantName), Read(context, OrganizationId));
        var (status, error, failJob) = SuperAttacher.Attach(context, labels);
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
