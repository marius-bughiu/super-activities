using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security;

namespace Super.Config.Activities.ViewModels;

/// <summary>Studio designer for <see cref="GetConfigValue"/>.</summary>
public sealed class GetConfigValueViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public GetConfigValueViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="GetConfigValue.Configuration"/>
    public DesignInArgument<LoadedConfiguration> Configuration { get; set; } = new();

    /// <inheritdoc cref="GetConfigValue.Key"/>
    public DesignInArgument<string> Key { get; set; } = new();

    /// <inheritdoc cref="GetConfigValue.ValueType"/>
    public DesignInArgument<string> ValueType { get; set; } = new();

    /// <inheritdoc cref="GetConfigValue.Required"/>
    public DesignInArgument<bool> Required { get; set; } = new();

    /// <inheritdoc cref="GetConfigValue.DefaultValue"/>
    public DesignInArgument<string> DefaultValue { get; set; } = new();

    /// <inheritdoc cref="GetConfigValue.Found"/>
    public DesignOutArgument<bool> Found { get; set; } = new();

    /// <inheritdoc cref="GetConfigValue.StringValue"/>
    public DesignOutArgument<string> StringValue { get; set; } = new();

    /// <inheritdoc cref="GetConfigValue.IntegerValue"/>
    public DesignOutArgument<int> IntegerValue { get; set; } = new();

    /// <inheritdoc cref="GetConfigValue.DecimalValue"/>
    public DesignOutArgument<decimal> DecimalValue { get; set; } = new();

    /// <inheritdoc cref="GetConfigValue.BooleanValue"/>
    public DesignOutArgument<bool> BooleanValue { get; set; } = new();

    /// <inheritdoc cref="GetConfigValue.SecretValue"/>
    public DesignOutArgument<SecureString> SecretValue { get; set; } = new();

    /// <summary>Shows the required key and the type of value to read on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        ConfigDesigner.Initialize(DisplayName);
        ConfigDesigner.Configure(Configuration, 0, "Configuration", GetConfigValue.ConfigurationDescription);
        ConfigDesigner.Configure(Key, 1, "Key", GetConfigValue.KeyDescription, principal: true);
        Key.IsRequired = true;
        ConfigDesigner.Configure(ValueType, 2, "Value type", GetConfigValue.ValueTypeDescription, principal: true);
        ConfigDesigner.Configure(Required, 3, "Required", GetConfigValue.RequiredDescription);
        ConfigDesigner.Configure(DefaultValue, 4, "Default value", GetConfigValue.DefaultValueDescription);
        ConfigDesigner.Configure(Found, 5, "Found", GetConfigValue.FoundDescription);
        ConfigDesigner.Configure(StringValue, 6, "String value", GetConfigValue.StringValueDescription);
        ConfigDesigner.Configure(IntegerValue, 7, "Integer value", GetConfigValue.IntegerValueDescription);
        ConfigDesigner.Configure(DecimalValue, 8, "Decimal value", GetConfigValue.DecimalValueDescription);
        ConfigDesigner.Configure(BooleanValue, 9, "Boolean value", GetConfigValue.BooleanValueDescription);
        ConfigDesigner.Configure(SecretValue, 10, "Secret value", GetConfigValue.SecretValueDescription);
    }
}
