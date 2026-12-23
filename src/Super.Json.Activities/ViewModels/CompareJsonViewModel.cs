using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using static Super.Json.Activities.ViewModels.PropertyDesign;

namespace Super.Json.Activities.ViewModels;

/// <summary>Studio designer for <see cref="CompareJson"/>.</summary>
public sealed class CompareJsonViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public CompareJsonViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="CompareJson.Expected"/>
    public DesignInArgument<object> Expected { get; set; } = new();

    /// <inheritdoc cref="CompareJson.Actual"/>
    public DesignInArgument<object> Actual { get; set; } = new();

    /// <inheritdoc cref="CompareJson.IgnoredPaths"/>
    public DesignInArgument<IEnumerable<string>> IgnoredPaths { get; set; } = new();

    /// <inheritdoc cref="CompareJson.IgnoreArrayOrder"/>
    public DesignInArgument<bool> IgnoreArrayOrder { get; set; } = new();

    /// <inheritdoc cref="CompareJson.AreEqual"/>
    public DesignOutArgument<bool> AreEqual { get; set; } = new();

    /// <inheritdoc cref="CompareJson.Differences"/>
    public DesignOutArgument<JsonDifference[]> Differences { get; set; } = new();

    /// <summary>Shows the required inputs on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow.";
        ConfigureRequired(Expected, 0, "Expected", CompareJson.ExpectedDescription);
        ConfigureRequired(Actual, 1, "Actual", CompareJson.ActualDescription);
        Configure(IgnoredPaths, 2, "Ignored paths", CompareJson.IgnoredPathsDescription);
        Configure(IgnoreArrayOrder, 3, "Ignore array order", CompareJson.IgnoreArrayOrderDescription);
        Configure(AreEqual, 4, "Are equal", CompareJson.AreEqualDescription);
        Configure(Differences, 5, "Differences", CompareJson.DifferencesDescription);
    }
}
