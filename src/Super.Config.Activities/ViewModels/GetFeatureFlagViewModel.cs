using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Config.Activities.ViewModels;

/// <summary>Studio designer for <see cref="GetFeatureFlag"/>.</summary>
public sealed class GetFeatureFlagViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public GetFeatureFlagViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="GetFeatureFlag.Key"/>
    public DesignInArgument<string> Key { get; set; } = new();

    /// <inheritdoc cref="GetFeatureFlag.ValueType"/>
    public DesignProperty<FlagValueType> ValueType { get; set; } = new();

    /// <inheritdoc cref="GetFeatureFlag.DefaultValue"/>
    public DesignInArgument<string> DefaultValue { get; set; } = new();

    /// <inheritdoc cref="GetFeatureFlag.Flags"/>
    public DesignInArgument<string> Flags { get; set; } = new();

    /// <inheritdoc cref="GetFeatureFlag.Refresh"/>
    public DesignInArgument<bool> Refresh { get; set; } = new();

    /// <inheritdoc cref="GetFeatureFlag.TargetingKey"/>
    public DesignInArgument<string> TargetingKey { get; set; } = new();

    /// <inheritdoc cref="GetFeatureFlag.Attributes"/>
    public DesignInArgument<Dictionary<string, object>> Attributes { get; set; } = new();

    /// <inheritdoc cref="GetFeatureFlag.BooleanValue"/>
    public DesignOutArgument<bool> BooleanValue { get; set; } = new();

    /// <inheritdoc cref="GetFeatureFlag.StringValue"/>
    public DesignOutArgument<string> StringValue { get; set; } = new();

    /// <inheritdoc cref="GetFeatureFlag.NumberValue"/>
    public DesignOutArgument<decimal> NumberValue { get; set; } = new();

    /// <inheritdoc cref="GetFeatureFlag.JsonValue"/>
    public DesignOutArgument<string> JsonValue { get; set; } = new();

    /// <inheritdoc cref="GetFeatureFlag.Variant"/>
    public DesignOutArgument<string> Variant { get; set; } = new();

    /// <inheritdoc cref="GetFeatureFlag.Reason"/>
    public DesignOutArgument<string> Reason { get; set; } = new();

    /// <inheritdoc cref="GetFeatureFlag.Source"/>
    public DesignOutArgument<string> Source { get; set; } = new();

    /// <summary>Shows the key, the type and the default value on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        ConfigDesigner.Initialize(DisplayName);
        ConfigDesigner.Configure(Key, 0, "Key", GetFeatureFlag.KeyDescription, principal: true);
        Key.IsRequired = true;
        ConfigDesigner.Configure(ValueType, 1, "Value type", GetFeatureFlag.ValueTypeDescription, principal: true);
        ConfigDesigner.Configure(DefaultValue, 2, "Default value", GetFeatureFlag.DefaultValueDescription, principal: true);
        ConfigDesigner.Configure(Flags, 3, "Flags", GetFeatureFlag.FlagsDescription);
        ConfigDesigner.Configure(Refresh, 4, "Refresh", GetFeatureFlag.RefreshDescription);
        ConfigDesigner.Configure(TargetingKey, 5, "Targeting key", GetFeatureFlag.TargetingKeyDescription);
        ConfigDesigner.Configure(Attributes, 6, "Attributes", GetFeatureFlag.AttributesDescription);
        ConfigDesigner.Configure(BooleanValue, 7, "Boolean value", GetFeatureFlag.BooleanValueDescription);
        ConfigDesigner.Configure(StringValue, 8, "String value", GetFeatureFlag.StringValueDescription);
        ConfigDesigner.Configure(NumberValue, 9, "Number value", GetFeatureFlag.NumberValueDescription);
        ConfigDesigner.Configure(JsonValue, 10, "JSON value", GetFeatureFlag.JsonValueDescription);
        ConfigDesigner.Configure(Variant, 11, "Variant", GetFeatureFlag.VariantDescription);
        ConfigDesigner.Configure(Reason, 12, "Reason", GetFeatureFlag.ReasonDescription);
        ConfigDesigner.Configure(Source, 13, "Source", GetFeatureFlag.SourceDescription);
    }
}
