using System.Activities;
using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Config.Activities.ViewModels;

/// <summary>Studio designer for <see cref="IfFeatureEnabled"/>.</summary>
public sealed class IfFeatureEnabledViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public IfFeatureEnabledViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="IfFeatureEnabled.Key"/>
    public DesignInArgument<string> Key { get; set; } = new();

    /// <inheritdoc cref="IfFeatureEnabled.DefaultValue"/>
    public DesignInArgument<bool> DefaultValue { get; set; } = new();

    /// <inheritdoc cref="IfFeatureEnabled.Flags"/>
    public DesignInArgument<string> Flags { get; set; } = new();

    /// <inheritdoc cref="IfFeatureEnabled.Refresh"/>
    public DesignInArgument<bool> Refresh { get; set; } = new();

    /// <inheritdoc cref="IfFeatureEnabled.TargetingKey"/>
    public DesignInArgument<string> TargetingKey { get; set; } = new();

    /// <inheritdoc cref="IfFeatureEnabled.Attributes"/>
    public DesignInArgument<Dictionary<string, object>> Attributes { get; set; } = new();

    /// <inheritdoc cref="IfFeatureEnabled.Then"/>
    public DesignProperty<ActivityAction> Then { get; set; } = new();

    /// <inheritdoc cref="IfFeatureEnabled.Else"/>
    public DesignProperty<ActivityAction> Else { get; set; } = new();

    /// <inheritdoc cref="IfFeatureEnabled.Enabled"/>
    public DesignOutArgument<bool> Enabled { get; set; } = new();

    /// <inheritdoc cref="IfFeatureEnabled.Variant"/>
    public DesignOutArgument<string> Variant { get; set; } = new();

    /// <inheritdoc cref="IfFeatureEnabled.Reason"/>
    public DesignOutArgument<string> Reason { get; set; } = new();

    /// <inheritdoc cref="IfFeatureEnabled.Source"/>
    public DesignOutArgument<string> Source { get; set; } = new();

    /// <summary>Shows the key and both groups of steps on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        ConfigDesigner.Initialize(DisplayName);
        ConfigDesigner.Configure(Key, 0, "Key", GetFeatureFlag.KeyDescription, principal: true);
        Key.IsRequired = true;
        ConfigDesigner.Configure(Then, 1, "Then", IfFeatureEnabled.ThenDescription, principal: true);
        Then.Widget = new DefaultWidget { Type = ViewModelWidgetType.Container };
        ConfigDesigner.Configure(Else, 2, "Else", IfFeatureEnabled.ElseDescription, principal: true);
        Else.Widget = new DefaultWidget { Type = ViewModelWidgetType.Container };
        ConfigDesigner.Configure(DefaultValue, 3, "Default value", IfFeatureEnabled.DefaultValueDescription);
        ConfigDesigner.Configure(Flags, 4, "Flags", GetFeatureFlag.FlagsDescription);
        ConfigDesigner.Configure(Refresh, 5, "Refresh", GetFeatureFlag.RefreshDescription);
        ConfigDesigner.Configure(TargetingKey, 6, "Targeting key", GetFeatureFlag.TargetingKeyDescription);
        ConfigDesigner.Configure(Attributes, 7, "Attributes", GetFeatureFlag.AttributesDescription);
        ConfigDesigner.Configure(Enabled, 8, "Enabled", IfFeatureEnabled.EnabledDescription);
        ConfigDesigner.Configure(Variant, 9, "Variant", GetFeatureFlag.VariantDescription);
        ConfigDesigner.Configure(Reason, 10, "Reason", GetFeatureFlag.ReasonDescription);
        ConfigDesigner.Configure(Source, 11, "Source", GetFeatureFlag.SourceDescription);
    }
}
