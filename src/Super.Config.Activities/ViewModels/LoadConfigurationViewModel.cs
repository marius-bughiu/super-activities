using System.Activities.DesignViewModels;
using System.Activities.ViewModels;
using System.Security;

namespace Super.Config.Activities.ViewModels;

/// <summary>Studio designer for <see cref="LoadConfiguration"/>.</summary>
public sealed class LoadConfigurationViewModel : DesignPropertiesViewModel
{
    /// <summary>Creates the designer using the services supplied by Studio.</summary>
    public LoadConfigurationViewModel(IDesignServices services) : base(services) { }

    /// <inheritdoc cref="LoadConfiguration.File"/>
    public DesignInArgument<string> File { get; set; } = new();

    /// <inheritdoc cref="LoadConfiguration.EnvironmentName"/>
    public DesignInArgument<string> EnvironmentName { get; set; } = new();

    /// <inheritdoc cref="LoadConfiguration.Workbook"/>
    public DesignInArgument<string> Workbook { get; set; } = new();

    /// <inheritdoc cref="LoadConfiguration.Rules"/>
    public DesignInArgument<string> Rules { get; set; } = new();

    /// <inheritdoc cref="LoadConfiguration.Overrides"/>
    public DesignInArgument<Dictionary<string, string>> Overrides { get; set; } = new();

    /// <inheritdoc cref="LoadConfiguration.Assets"/>
    public DesignInArgument<Dictionary<string, string>> Assets { get; set; } = new();

    /// <inheritdoc cref="LoadConfiguration.Credentials"/>
    public DesignInArgument<Dictionary<string, SecureString>> Credentials { get; set; } = new();

    /// <inheritdoc cref="LoadConfiguration.AssetPrefix"/>
    public DesignInArgument<string> AssetPrefix { get; set; } = new();

    /// <inheritdoc cref="LoadConfiguration.RequiredQueues"/>
    public DesignInArgument<string[]> RequiredQueues { get; set; } = new();

    /// <inheritdoc cref="LoadConfiguration.AvailableQueues"/>
    public DesignInArgument<string[]> AvailableQueues { get; set; } = new();

    /// <inheritdoc cref="LoadConfiguration.FolderId"/>
    public DesignInArgument<long> FolderId { get; set; } = new();

    /// <inheritdoc cref="LoadConfiguration.RobotId"/>
    public DesignInArgument<long> RobotId { get; set; } = new();

    /// <inheritdoc cref="LoadConfiguration.Scope"/>
    public DesignInArgument<string> Scope { get; set; } = new();

    /// <inheritdoc cref="LoadConfiguration.Configuration"/>
    public DesignOutArgument<LoadedConfiguration> Configuration { get; set; } = new();

    /// <inheritdoc cref="LoadConfiguration.Provenance"/>
    public DesignOutArgument<Dictionary<string, string>> Provenance { get; set; } = new();

    /// <summary>Shows the base file and resulting configuration handle on the activity card.</summary>
    protected override void InitializeModel()
    {
        base.InitializeModel();
        ConfigDesigner.Initialize(DisplayName);
        ConfigDesigner.Configure(File, 0, "File", LoadConfiguration.FileDescription, principal: true);
        ConfigDesigner.Configure(EnvironmentName, 1, "Environment name", LoadConfiguration.EnvironmentNameDescription);
        ConfigDesigner.Configure(Workbook, 2, "Workbook", LoadConfiguration.WorkbookDescription);
        ConfigDesigner.Configure(Rules, 3, "Rules", LoadConfiguration.RulesDescription);
        ConfigDesigner.Configure(Overrides, 4, "Overrides", LoadConfiguration.OverridesDescription);
        ConfigDesigner.Configure(Assets, 5, "Assets", LoadConfiguration.AssetsDescription);
        ConfigDesigner.Configure(Credentials, 6, "Credentials", LoadConfiguration.CredentialsDescription);
        ConfigDesigner.Configure(AssetPrefix, 7, "Asset prefix", LoadConfiguration.AssetPrefixDescription);
        ConfigDesigner.Configure(RequiredQueues, 8, "Required queues", LoadConfiguration.RequiredQueuesDescription);
        ConfigDesigner.Configure(AvailableQueues, 9, "Available queues", LoadConfiguration.AvailableQueuesDescription);
        ConfigDesigner.Configure(FolderId, 10, "Folder ID", LoadConfiguration.FolderIdDescription);
        ConfigDesigner.Configure(RobotId, 11, "Robot ID", LoadConfiguration.RobotIdDescription);
        ConfigDesigner.Configure(Scope, 12, "Scope", LoadConfiguration.ScopeDescription);
        ConfigDesigner.Configure(Configuration, 13, "Configuration", LoadConfiguration.ConfigurationDescription, principal: true);
        ConfigDesigner.Configure(Provenance, 14, "Provenance", LoadConfiguration.ProvenanceDescription);
    }
}
