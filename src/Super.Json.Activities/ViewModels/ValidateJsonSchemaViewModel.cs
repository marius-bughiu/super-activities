using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Json.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ValidateJsonSchema"/>.</summary>
public sealed class ValidateJsonSchemaViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ValidateJsonSchemaViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ValidateJsonSchema.Data"/>
    public DesignInArgument<object> Data { get; set; } = new();

    /// <inheritdoc cref="ValidateJsonSchema.Schema"/>
    public DesignInArgument<string> Schema { get; set; } = new();

    /// <inheritdoc cref="ValidateJsonSchema.ThrowOnInvalid"/>
    public DesignInArgument<bool> ThrowOnInvalid { get; set; } = new();

    /// <inheritdoc cref="ValidateJsonSchema.IsValid"/>
    public DesignOutArgument<bool> IsValid { get; set; } = new();

    /// <inheritdoc cref="ValidateJsonSchema.Errors"/>
    public DesignOutArgument<JsonValidationError[]> Errors { get; set; } = new();

    /// <summary>Shows the required inputs on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DisplayName.DisplayName = "Display name";
        DisplayName.Tooltip = "Name of this validation step in the workflow.";
        Configure(Data, 0, "Data", ValidateJsonSchema.DataDescription);
        Data.IsRequired = true;
        Data.IsPrincipal = true;
        Configure(Schema, 1, "Schema", ValidateJsonSchema.SchemaDescription);
        Schema.IsRequired = true;
        Schema.IsPrincipal = true;
        Configure(ThrowOnInvalid, 2, "Throw on invalid", ValidateJsonSchema.ThrowOnInvalidDescription);
        Configure(IsValid, 3, "Is valid", ValidateJsonSchema.IsValidDescription);
        Configure(Errors, 4, "Errors", ValidateJsonSchema.ErrorsDescription);
    }

    private static void Configure(DesignProperty property, int order, string label, string description)
    {
        property.OrderIndex = order;
        property.DisplayName = label;
        property.Tooltip = description;
    }
}
