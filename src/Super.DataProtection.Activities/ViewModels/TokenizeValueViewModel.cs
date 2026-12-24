using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security;

namespace Super.DataProtection.Activities.ViewModels;

/// <summary>Studio designer for <see cref="TokenizeValue"/>.</summary>
public sealed class TokenizeValueViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public TokenizeValueViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="TokenizeValue.Value"/>
    public DesignInArgument<string> Value { get; set; } = new();

    /// <inheritdoc cref="TokenizeValue.Key"/>
    public DesignInArgument<SecureString> Key { get; set; } = new();

    /// <inheritdoc cref="TokenizeValue.KeyId"/>
    public DesignInArgument<string> KeyId { get; set; } = new();

    /// <inheritdoc cref="TokenizeValue.Context"/>
    public DesignInArgument<string> Context { get; set; } = new();

    /// <inheritdoc cref="TokenizeValue.Token"/>
    public DesignOutArgument<string> Token { get; set; } = new();

    /// <summary>Shows the inputs and the result on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DataProtectionDesigner.Initialize(DisplayName);
        DataProtectionDesigner.Configure(Value, 1, "Value", TokenizeValue.ValueDescription, required: true);
        DataProtectionDesigner.Configure(Key, 2, "Key", DataKey.Description, required: true);
        DataProtectionDesigner.Configure(KeyId, 3, "Key ID", TokenizeValue.KeyIdDescription);
        DataProtectionDesigner.Configure(Context, 4, "Context", TokenizeValue.ContextDescription, principal: true);
        DataProtectionDesigner.Configure(Token, 5, "Token", TokenizeValue.TokenDescription, principal: true);
    }
}
