using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security;

namespace Super.DataProtection.Activities.ViewModels;

/// <summary>Studio designer for <see cref="HashForJoin"/>.</summary>
public sealed class HashForJoinViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public HashForJoinViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="HashForJoin.Value"/>
    public DesignInArgument<string> Value { get; set; } = new();

    /// <inheritdoc cref="HashForJoin.Key"/>
    public DesignInArgument<SecureString> Key { get; set; } = new();

    /// <inheritdoc cref="HashForJoin.Hash"/>
    public DesignOutArgument<string> Hash { get; set; } = new();

    /// <summary>Shows the inputs and the result on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        DataProtectionDesigner.Initialize(DisplayName);
        DataProtectionDesigner.Configure(Value, 1, "Value", HashForJoin.ValueDescription, required: true);
        DataProtectionDesigner.Configure(Key, 2, "Key", HashForJoin.KeyDescription, required: true);
        DataProtectionDesigner.Configure(Hash, 3, "Hash", HashForJoin.HashDescription, principal: true);
    }
}
