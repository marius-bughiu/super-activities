using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using Newtonsoft.Json.Linq;
using static Super.Json.Activities.ViewModels.PropertyDesign;

namespace Super.Json.Activities.ViewModels;

/// <summary>Studio designer for <see cref="SetJsonValue"/>.</summary>
public sealed class SetJsonValueViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public SetJsonValueViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="SetJsonValue.Document"/>
    public DesignInArgument<object> Document { get; set; } = new();

    /// <inheritdoc cref="SetJsonValue.Pointer"/>
    public DesignInArgument<string> Pointer { get; set; } = new();

    /// <inheritdoc cref="SetJsonValue.Value"/>
    public DesignInArgument<object> Value { get; set; } = new();

    /// <inheritdoc cref="SetJsonValue.ValueIsJson"/>
    public DesignInArgument<bool> ValueIsJson { get; set; } = new();

    /// <inheritdoc cref="SetJsonValue.CreateParents"/>
    public DesignInArgument<bool> CreateParents { get; set; } = new();

    /// <inheritdoc cref="SetJsonValue.Result"/>
    public DesignOutArgument<JToken> Result { get; set; } = new();

    /// <summary>Shows the required inputs on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this step in the workflow.";
        ConfigureRequired(Document, 0, "Document", SetJsonValue.DocumentDescription);
        ConfigureRequired(Pointer, 1, "Pointer", SetJsonValue.PointerDescription);
        Configure(Value, 2, "Value", SetJsonValue.ValueDescription);
        Value.IsPrincipal = true;
        Configure(ValueIsJson, 3, "Value is JSON", SetJsonValue.ValueIsJsonDescription);
        Configure(CreateParents, 4, "Create parents", SetJsonValue.CreateParentsDescription);
        Configure(Result, 5, "Result", SetJsonValue.ResultDescription);
    }
}
