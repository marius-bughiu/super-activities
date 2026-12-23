using System.Activities;
using System.ComponentModel;
using System.Security;
using Super.Extensions;

namespace Super.Config.Activities;

/// <summary>Resolves file, workbook, asset and workflow settings through the Super configuration resolver before initialization.</summary>
[DisplayName("Load Configuration")]
[Description("Resolves file, workbook, asset and workflow settings through the Super configuration resolver before initialization.")]
public sealed partial class LoadConfiguration : NativeActivity, ISuppressArgumentCapture
{
    internal const string FileDescription = "Optional base JSON or YAML file. Relative paths start in the Robot project directory.";
    internal const string EnvironmentNameDescription = "Optional environment name. With a base file, requires a matching file such as config.Test.json.";
    internal const string WorkbookDescription = "Optional REFramework Config.xlsx to import before the base file.";
    internal const string RulesDescription = "Optional JSON object declaring types, required keys and numeric ranges. Declare environment-only keys here.";
    internal const string OverridesDescription = "Optional non-secret settings or asset references. Environment variables take precedence.";
    internal const string AssetsDescription = "Optional non-secret values keyed by asset name, such as results from Get Asset.";
    internal const string CredentialsDescription = "Optional protected values keyed by asset name. Refer to them with asset:Name.";
    internal const string AssetPrefixDescription = "Optional prefix to strip from matching asset names to obtain additional setting keys.";
    internal const string RequiredQueuesDescription = "Optional queue names to verify in the selected folder.";
    internal const string AvailableQueuesDescription = "Optional snapshot of queue names in the folder when using workflow-supplied values.";
    internal const string FolderIdDescription = "Positive folder ID for opt-in Robot API reads. Leave unset for local operation.";
    internal const string RobotIdDescription = "Positive Robot ID for retrieving text, Boolean or integer assets from Orchestrator.";
    internal const string ScopeDescription = "Approved Robot access scope for Orchestrator reads. Leave blank for local operation.";
    internal const string ConfigurationDescription = "Handle to this run’s configuration. No resolved values are stored in the handle.";
    internal const string ProvenanceDescription = "Setting names and winning sources. Values and asset names are omitted.";

    /// <summary>Creates a Load Configuration activity.</summary>
    public LoadConfiguration()
    {
        DisplayName = "Load Configuration";
        _sources = new ReadStep(_request, sources: true);
        _resources = new ReadStep(_request, sources: false);
    }

    /// <summary>Optional base JSON or YAML file. Relative paths start in the Robot project directory.</summary>
    [Description(FileDescription)]
    public InArgument<string>? File { get; set; } = new();

    /// <summary>Optional environment name. With a base file, requires a matching file such as config.Test.json.</summary>
    [Description(EnvironmentNameDescription)]
    public InArgument<string>? EnvironmentName { get; set; } = new();

    /// <summary>Optional REFramework Config.xlsx to import before the base file.</summary>
    [Description(WorkbookDescription)]
    public InArgument<string>? Workbook { get; set; } = new();

    /// <summary>Optional JSON object declaring types, required keys and numeric ranges. Declare environment-only keys here.</summary>
    [Description(RulesDescription)]
    public InArgument<string>? Rules { get; set; } = new();

    /// <summary>Optional non-secret settings or asset references. Environment variables take precedence.</summary>
    [Description(OverridesDescription)]
    public InArgument<Dictionary<string, string>>? Overrides { get; set; } = new();

    /// <summary>Optional non-secret values keyed by asset name, such as results from Get Asset.</summary>
    [Description(AssetsDescription)]
    public InArgument<Dictionary<string, string>>? Assets { get; set; } = new();

    /// <summary>Optional protected values keyed by asset name. Refer to them with asset:Name.</summary>
    [Description(CredentialsDescription)]
    public InArgument<Dictionary<string, SecureString>>? Credentials { get; set; } = new();

    /// <summary>Optional prefix to strip from matching asset names to obtain additional setting keys.</summary>
    [Description(AssetPrefixDescription)]
    public InArgument<string>? AssetPrefix { get; set; } = new();

    /// <summary>Optional queue names to verify in the selected folder.</summary>
    [Description(RequiredQueuesDescription)]
    public InArgument<string[]>? RequiredQueues { get; set; } = new();

    /// <summary>Optional snapshot of queue names in the folder when using workflow-supplied values.</summary>
    [Description(AvailableQueuesDescription)]
    public InArgument<string[]>? AvailableQueues { get; set; } = new();

    /// <summary>Positive folder ID for opt-in Robot API reads. Leave unset for local operation.</summary>
    [Description(FolderIdDescription)]
    public InArgument<long>? FolderId { get; set; } = new();

    /// <summary>Positive Robot ID for retrieving text, Boolean or integer assets from Orchestrator.</summary>
    [Description(RobotIdDescription)]
    public InArgument<long>? RobotId { get; set; } = new();

    /// <summary>Approved Robot access scope for Orchestrator reads. Leave blank for local operation.</summary>
    [Description(ScopeDescription)]
    public InArgument<string>? Scope { get; set; } = new();

    /// <summary>Handle to this run’s configuration. No resolved values are stored in the handle.</summary>
    [Description(ConfigurationDescription)]
    public OutArgument<LoadedConfiguration>? Configuration { get; set; } = new();

    /// <summary>Setting names and winning sources. Values and asset names are omitted.</summary>
    [Description(ProvenanceDescription)]
    public OutArgument<Dictionary<string, string>>? Provenance { get; set; } = new();

    /// <inheritdoc />
    protected override void CacheMetadata(NativeActivityMetadata metadata)
    {
        base.CacheMetadata(metadata);
        metadata.AddDefaultExtensionProvider(static () => new RunConfigurationState());
        metadata.AddImplementationVariable(_request);
        metadata.AddImplementationVariable(_noPersist);
        metadata.AddImplementationChild(_sources);
        metadata.AddImplementationChild(_resources);
    }
}
