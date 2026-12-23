using System.Activities.DesignViewModels;
using System.Activities.ViewModels;

namespace Super.Config.Activities.ViewModels;

/// <summary>Studio designer for <see cref="ValidateConfiguration"/>.</summary>
public sealed class ValidateConfigurationViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public ValidateConfigurationViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="ValidateConfiguration.Configuration"/>
    public DesignInArgument<LoadedConfiguration> Configuration { get; set; } = new();

    /// <inheritdoc cref="ValidateConfiguration.Rules"/>
    public DesignInArgument<string> Rules { get; set; } = new();

    /// <inheritdoc cref="ValidateConfiguration.Schema"/>
    public DesignInArgument<string> Schema { get; set; } = new();

    /// <inheritdoc cref="ValidateConfiguration.RequiredQueues"/>
    public DesignInArgument<string[]> RequiredQueues { get; set; } = new();

    /// <inheritdoc cref="ValidateConfiguration.ThrowOnInvalid"/>
    public DesignInArgument<bool> ThrowOnInvalid { get; set; } = new();

    /// <inheritdoc cref="ValidateConfiguration.IsValid"/>
    public DesignOutArgument<bool> IsValid { get; set; } = new();

    /// <inheritdoc cref="ValidateConfiguration.Errors"/>
    public DesignOutArgument<string[]> Errors { get; set; } = new();

    /// <summary>Shows the configuration handle and validation result on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        ConfigDesigner.Initialize(DisplayName);
        ConfigDesigner.Configure(Configuration, 0, "Configuration", ValidateConfiguration.ConfigurationDescription, principal: true);
        ConfigDesigner.Configure(Rules, 1, "Rules", ValidateConfiguration.RulesDescription);
        ConfigDesigner.Configure(Schema, 2, "Schema", ValidateConfiguration.SchemaDescription);
        ConfigDesigner.Configure(RequiredQueues, 3, "Required queues", ValidateConfiguration.RequiredQueuesDescription);
        ConfigDesigner.Configure(ThrowOnInvalid, 4, "Throw on invalid", ValidateConfiguration.ThrowOnInvalidDescription);
        ConfigDesigner.Configure(IsValid, 5, "Is valid", ValidateConfiguration.IsValidDescription, principal: true);
        ConfigDesigner.Configure(Errors, 6, "Errors", ValidateConfiguration.ErrorsDescription);
    }
}
