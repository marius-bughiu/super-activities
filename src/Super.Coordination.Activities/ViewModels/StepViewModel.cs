using System.Activities.DesignViewModels;
using System.Security;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for the server and key of an activity that reads or changes one step.</summary>
public abstract class StepViewModel : DesignPropertiesViewModel
{
    private protected StepViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="StepActivity.Provider"/>
    public DesignProperty<CoordinationProvider> Provider { get; set; } = new();
    /// <inheritdoc cref="StepActivity.ConnectionString"/>
    public DesignInArgument<SecureString> ConnectionString { get; set; } = new();
    /// <inheritdoc cref="StepActivity.Key"/>
    public DesignInArgument<string> Key { get; set; } = new();
    /// <inheritdoc cref="StepActivity.KeyScope"/>
    public DesignProperty<KeyScope> KeyScope { get; set; } = new();
    /// <inheritdoc cref="StepActivity.QueueItem"/>
    public DesignInArgument<string> QueueItem { get; set; } = new();

    /// <summary>Configures the key above the server settings.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        ConfigureKey(Key, KeyScope, QueueItem);
        CoordinationViewModel.ConfigureServer(DisplayName, Provider, ConnectionString);
    }

    internal static void ConfigureKey(DesignInArgument<string> key, DesignProperty<KeyScope> scope, DesignInArgument<string> item)
    {
        CoordinationViewModel.Configure(key, 1, "Key", StepKey.KeyDescription);
        key.IsPrincipal = true;
        key.IsRequired = true;
        CoordinationViewModel.Configure(scope, 2, "Key scope", StepKey.ScopeDescription);
        scope.IsPrincipal = true;
        CoordinationViewModel.Choose(scope, static value => value == Activities.KeyScope.QueueItem ? "Queue item" : value.ToString());
        CoordinationViewModel.Configure(item, 3, "Queue item", StepKey.QueueItemDescription);
        item.IsPrincipal = true;
    }
}
