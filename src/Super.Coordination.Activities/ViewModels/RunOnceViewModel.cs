using System.Activities.DesignViewModels;

namespace Super.Coordination.Activities.ViewModels;

/// <summary>Studio designer for <see cref="RunOnce"/>.</summary>
public sealed class RunOnceViewModel : CoordinationScopeViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public RunOnceViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="RunOnce.Key"/>
    public DesignInArgument<string> Key { get; set; } = new();
    /// <inheritdoc cref="RunOnce.KeyScope"/>
    public DesignProperty<KeyScope> KeyScope { get; set; } = new();
    /// <inheritdoc cref="RunOnce.QueueItem"/>
    public DesignInArgument<string> QueueItem { get; set; } = new();
    /// <inheritdoc cref="RunOnce.Retention"/>
    public DesignInArgument<TimeSpan> Retention { get; set; } = new();
    /// <inheritdoc cref="RunOnce.Outputs"/>
    public DesignInOutArgument<Dictionary<string, object>> Outputs { get; set; } = new();
    /// <inheritdoc cref="RunOnce.Skipped"/>
    public DesignOutArgument<bool> Skipped { get; set; } = new();

    /// <summary>Configures the key, its scope and what is kept about the finished step.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        StepViewModel.ConfigureKey(Key, KeyScope, QueueItem);
        Configure(Retention, 14, "Retention", StepKey.RetentionDescription);
        Configure(Outputs, 15, "Outputs", RunOnce.OutputsDescription);
        Configure(Skipped, 16, "Skipped", RunOnce.SkippedDescription);
    }
}
