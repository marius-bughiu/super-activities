using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security;

namespace Super.DataProtection.Activities.ViewModels;

/// <summary>Studio designer for <see cref="DetokenizeValue"/>.</summary>
public sealed class DetokenizeValueViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public DetokenizeValueViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="DetokenizeValue.Token"/>
    public DesignInArgument<string> Token { get; set; } = new();

    /// <inheritdoc cref="DetokenizeValue.Key"/>
    public DesignInArgument<SecureString> Key { get; set; } = new();

    /// <inheritdoc cref="DetokenizeValue.Context"/>
    public DesignInArgument<string> Context { get; set; } = new();

    /// <inheritdoc cref="DetokenizeValue.Value"/>
    public DesignOutArgument<string> Value { get; set; } = new();

    /// <summary>Shows the inputs and the result on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DataProtectionDesigner.Initialize(DisplayName);
        DataProtectionDesigner.Configure(Token, 1, "Token", DetokenizeValue.TokenDescription, required: true);
        DataProtectionDesigner.Configure(Key, 2, "Key", DataKey.Description, required: true);
        DataProtectionDesigner.Configure(Context, 3, "Context", DetokenizeValue.ContextDescription, principal: true);
        DataProtectionDesigner.Configure(Value, 4, "Value", DetokenizeValue.ValueDescription, principal: true);
    }
}
