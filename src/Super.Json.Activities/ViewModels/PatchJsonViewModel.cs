using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using Newtonsoft.Json.Linq;
using static Super.Json.Activities.ViewModels.PropertyDesign;

namespace Super.Json.Activities.ViewModels;

/// <summary>Studio designer for <see cref="PatchJson"/>.</summary>
public sealed class PatchJsonViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public PatchJsonViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="PatchJson.Document"/>
    public DesignInArgument<object> Document { get; set; } = new();

    /// <inheritdoc cref="PatchJson.Patch"/>
    public DesignInArgument<object> Patch { get; set; } = new();

    /// <inheritdoc cref="PatchJson.Result"/>
    public DesignOutArgument<JToken> Result { get; set; } = new();

    /// <summary>Shows the required inputs on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow.";
        ConfigureRequired(Document, 0, "Document", PatchJson.DocumentDescription);
        ConfigureRequired(Patch, 1, "Patch", PatchJson.PatchDescription);
        Configure(Result, 2, "Result", PatchJson.ResultDescription);
    }
}
