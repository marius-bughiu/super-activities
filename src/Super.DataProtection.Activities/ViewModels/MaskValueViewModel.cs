using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.DataProtection.Activities.ViewModels;

/// <summary>Studio designer for <see cref="MaskValue"/>.</summary>
public sealed class MaskValueViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public MaskValueViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="MaskValue.Value"/>
    public DesignInArgument<string> Value { get; set; } = new();

    /// <inheritdoc cref="MaskValue.Format"/>
    public DesignProperty<MaskFormat> Format { get; set; } = new();

    /// <inheritdoc cref="MaskValue.Pattern"/>
    public DesignInArgument<string> Pattern { get; set; } = new();

    /// <inheritdoc cref="MaskValue.MaskedValue"/>
    public DesignOutArgument<string> MaskedValue { get; set; } = new();

    /// <summary>Shows the inputs and the result on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DataProtectionDesigner.Initialize(DisplayName);
        DataProtectionDesigner.Configure(Value, 1, "Value", MaskValue.ValueDescription, required: true);
        DataProtectionDesigner.Configure(Format, 2, "Format", MaskValue.FormatDescription, principal: true);
        Format.Widget = new DefaultWidget { Type = ViewModelWidgetType.Dropdown };
        Format.ConfigureDataSource(source => source
            .WithId(value => value.ToString())
            .WithLabel(value => value.ToString())
            .WithData(Enum.GetValues<MaskFormat>()));
        DataProtectionDesigner.Configure(Pattern, 3, "Pattern", MaskValue.PatternDescription, principal: true);
        DataProtectionDesigner.Configure(MaskedValue, 4, "Masked value", MaskValue.MaskedValueDescription, principal: true);
    }
}
