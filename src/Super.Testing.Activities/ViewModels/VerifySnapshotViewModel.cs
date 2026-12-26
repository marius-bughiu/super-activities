using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Testing.Activities.ViewModels;

/// <summary>Studio designer for <see cref="VerifySnapshot"/>.</summary>
public sealed class VerifySnapshotViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public VerifySnapshotViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="VerifySnapshot.Actual"/>
    public DesignInArgument<object> Actual { get; set; } = new();
    /// <inheritdoc cref="VerifySnapshot.SnapshotName"/>
    public DesignInArgument<string> SnapshotName { get; set; } = new();
    /// <inheritdoc cref="VerifySnapshot.IgnoredPaths"/>
    public DesignInArgument<IEnumerable<string>> IgnoredPaths { get; set; } = new();
    /// <inheritdoc cref="VerifySnapshot.IgnoreArrayOrder"/>
    public DesignInArgument<bool> IgnoreArrayOrder { get; set; } = new();
    /// <inheritdoc cref="VerifySnapshot.ScrubPatterns"/>
    public DesignInArgument<IEnumerable<string>> ScrubPatterns { get; set; } = new();
    /// <inheritdoc cref="VerifySnapshot.ThrowOnMismatch"/>
    public DesignInArgument<bool> ThrowOnMismatch { get; set; } = new();
    /// <inheritdoc cref="VerifySnapshot.Matches"/>
    public DesignOutArgument<bool> Matches { get; set; } = new();
    /// <inheritdoc cref="VerifySnapshot.Diff"/>
    public DesignOutArgument<string> Diff { get; set; } = new();
    /// <inheritdoc cref="VerifySnapshot.Updated"/>
    public DesignOutArgument<bool> Updated { get; set; } = new();

    /// <summary>Configures the inputs and outputs.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        TestingDesigner.Name(DisplayName);
        TestingDesigner.Configure(Actual, 0, "Actual", VerifySnapshot.ActualDescription, required: true);
        TestingDesigner.Configure(SnapshotName, 1, "Snapshot name", VerifySnapshot.SnapshotNameDescription, required: true);
        TestingDesigner.Configure(IgnoredPaths, 2, "Ignored paths", VerifySnapshot.IgnoredPathsDescription);
        TestingDesigner.Configure(IgnoreArrayOrder, 3, "Ignore array order", VerifySnapshot.IgnoreArrayOrderDescription);
        TestingDesigner.Configure(ScrubPatterns, 4, "Scrub patterns", VerifySnapshot.ScrubPatternsDescription);
        TestingDesigner.Configure(ThrowOnMismatch, 5, "Throw on mismatch", VerifySnapshot.ThrowOnMismatchDescription);
        TestingDesigner.Configure(Matches, 6, "Matches", VerifySnapshot.MatchesDescription, principal: true);
        TestingDesigner.Configure(Diff, 7, "Diff", VerifySnapshot.DiffDescription, principal: true);
        TestingDesigner.Configure(Updated, 8, "Updated", VerifySnapshot.UpdatedDescription);
    }
}
