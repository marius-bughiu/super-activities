using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using Newtonsoft.Json.Linq;
using static Super.Json.Activities.ViewModels.PropertyDesign;

namespace Super.Json.Activities.ViewModels;

/// <summary>Studio designer for <see cref="RemoveJsonValue"/>.</summary>
public sealed class RemoveJsonValueViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public RemoveJsonValueViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="RemoveJsonValue.Document"/>
    public DesignInArgument<object> Document { get; set; } = new();

    /// <inheritdoc cref="RemoveJsonValue.Pointer"/>
    public DesignInArgument<string> Pointer { get; set; } = new();

    /// <inheritdoc cref="RemoveJsonValue.Result"/>
    public DesignOutArgument<JToken> Result { get; set; } = new();

    /// <inheritdoc cref="RemoveJsonValue.Removed"/>
    public DesignOutArgument<bool> Removed { get; set; } = new();

    /// <summary>Shows the required inputs on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow.";
        ConfigureRequired(Document, 0, "Document", RemoveJsonValue.DocumentDescription);
        ConfigureRequired(Pointer, 1, "Pointer", RemoveJsonValue.PointerDescription);
        Configure(Result, 2, "Result", RemoveJsonValue.ResultDescription);
        Configure(Removed, 3, "Removed", RemoveJsonValue.RemovedDescription);
    }
}
