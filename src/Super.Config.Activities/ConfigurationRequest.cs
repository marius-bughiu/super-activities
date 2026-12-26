using System.Security;
using Super.Extensions;
using Super.Orchestrator;

namespace Super.Config.Activities;

#pragma warning disable SUPEREXP001
internal sealed class ConfigurationRequest
{
    internal ConfigurationCatalog Catalog { get; init; } = new();
    internal List<string> Errors { get; } = new();
    internal RunConfiguration Reader { get; set; } = null!;
    internal RunConfiguration Original { get; init; } = null!;
    internal string ProjectDirectory { get; init; } = "";
    internal string? File { get; init; }
    internal string? EnvironmentName { get; init; }
    internal string? Workbook { get; init; }
    internal string? Rules { get; init; }
    internal string? Prefix { get; init; }
    internal string[] RequiredQueues { get; init; } = [];
    internal string[]? AvailableQueues { get; init; }
    internal long FolderId { get; init; }
    internal long RobotId { get; init; }
    private readonly Dictionary<string, string> _keys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _literals = new(StringComparer.Ordinal);
    internal string? Scope { get; init; }
    private string? _levelAsset;

    /// <summary>True if only the capture level needs the folder, and the run can do without it.</summary>
    internal bool CanSkipFolder => RequiredQueues.Length == 0 && Catalog.FolderAssets.All(name => name == _levelAsset);

    internal void Supply(Dictionary<string, string>? overrides, Dictionary<string, string>? assets,
        Dictionary<string, SecureString>? credentials)
    {
        if (overrides?.Count > 4096 || assets?.Count > 4096 || credentials?.Count > 4096)
            throw new InvalidOperationException("The configuration inputs exceed 4,096 entries.");
        foreach (var (name, value) in assets ?? [])
        {
            if (!ValidName(name) || value == null)
                throw new InvalidOperationException("Provide valid asset names and values.");
            Catalog.Assets.Add(name, value);
        }
        foreach (var (name, value) in credentials ?? [])
        {
            if (!ValidName(name) || value == null || Catalog.Assets.ContainsKey(name))
                throw new InvalidOperationException("Provide distinct credential names and protected values.");
            Catalog.Credentials.Add(name, value);
        }
        foreach (var (key, value) in overrides ?? [])
        {
            if (!MachineConfiguration.ValidKey(key) || value == null)
                throw new InvalidOperationException("Provide valid override keys and values.");
            Catalog.Overrides.Add(key, value);
        }
    }

    private static bool ValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 256 && !name.Any(char.IsControl);

    internal void CheckAccess(string? scope)
    {
        if (FolderId < 0 || RobotId < 0 || FolderId == 0 && RobotId != 0 ||
            (FolderId == 0) != string.IsNullOrWhiteSpace(scope) || FolderId > 0 && AvailableQueues != null)
            throw new InvalidOperationException("For Robot reads supply a positive folder ID and scope. Use a queue snapshot only in local mode.");
        if (RequiredQueues.Length > 256 || RequiredQueues.Any(q => !ValidName(q)) ||
            AvailableQueues?.Any(q => !ValidName(q)) == true || !string.IsNullOrEmpty(Prefix) && !ValidName(Prefix))
            throw new InvalidOperationException("Provide a valid asset prefix and queue names. Require at most 256 queues.");
    }

    internal async Task ReadSourcesAsync(OrchestratorClient? client, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            foreach (var (key, rule) in SettingRule.Parse(Rules))
            {
                Catalog.Rules.Add(key, rule);
                AddKey(key);
            }
        }
        catch (FormatException) { Errors.Add("Invalid setting declarations."); }
        if (!string.IsNullOrEmpty(Workbook)) ReadFile(Workbook, ConfigurationSource.Workbook);
        if (!string.IsNullOrEmpty(File)) ReadFile(File, ConfigurationSource.BaseFile);
        if (!string.IsNullOrEmpty(EnvironmentName))
        {
            if (string.IsNullOrEmpty(File) || EnvironmentName.Length > 64 ||
                EnvironmentName.Any(c => c is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_')))
                Errors.Add("An environment requires a base file and a simple name.");
            else
                ReadFile(Path.ChangeExtension(File, EnvironmentName + Path.GetExtension(File)), ConfigurationSource.Overlay);
        }
        foreach (var (key, value) in Catalog.Overrides) AddValue(key, value);

        var folder = client == null ? null : OrchestratorFolder.ById(FolderId);
        if (!string.IsNullOrEmpty(Prefix))
        {
            var names = Catalog.Assets.Keys.Concat(Catalog.Credentials.Keys).ToHashSet(StringComparer.Ordinal);
            if (client != null)
                names.UnionWith(await client.AssetNamesAsync(folder!, Prefix, token).ConfigureAwait(false));
            foreach (string name in names.Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)))
            {
                string key = name[Prefix.Length..];
                if (!AddKey(key)) continue;
                Catalog.Bindings.Add(key, name);
                if (Catalog.Credentials.ContainsKey(name)) Catalog.SecretKeys.Add(key);
            }
        }

    }

    // Only the workflow thread can read Studio defaults and host services.
    // Discover every secret alias before requesting a single asset value.
    internal void SelectBindings()
    {
        Catalog.SecretAssets.UnionWith(Catalog.Credentials.Keys);
        var selected = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in _keys.Values)
        {
            if (Catalog.Rules.GetValueOrDefault(key)?.Type == SettingType.Secret || ValueRedaction.Default.IsSensitiveName(key))
                Catalog.SecretKeys.Add(key);
            try
            {
                if (Reader.SelectForLoad(key) is not { } name) continue;
                selected.Add(key, name);
                if (Catalog.SecretKeys.Contains(key)) Catalog.SecretAssets.Add(name);
            }
            catch (ConfigurationFailure) { Errors.Add($"{key} could not be resolved. Check the setting source."); }
        }
        if (selected.TryGetValue(SuperExtensionsSettingKeys.CaptureLevel, out var level) &&
            selected.Values.Count(name => name == level) == 1 && !LevelIsRequired()) _levelAsset = level;

        foreach (var key in _keys.Values)
        {
            if (selected.TryGetValue(key, out var name))
            {
                if (Catalog.SecretAssets.Contains(name)) Catalog.SecretKeys.Add(key);
                else if (FolderId > 0 && !Catalog.Assets.ContainsKey(name)) Catalog.FolderAssets.Add(name);
            }
            if (Catalog.SecretKeys.Contains(key))
            {
                var rule = Catalog.Rules.GetValueOrDefault(key);
                if (_literals.Contains(key)) Errors.Add($"{key} requires an asset reference. Remove the literal.");
                if (rule != null && rule.Type != SettingType.Secret) Errors.Add($"{key} must use type Secret.");
                Catalog.Rules[key] = rule == null ? new(SettingType.Secret) : rule with { Type = SettingType.Secret };
            }
            else Catalog.Rules.TryAdd(key, new());
        }
    }

    private bool LevelIsRequired()
    {
        try { return CaptureLevels.IsRequired(Reader); }
        // The validation reports an invalid entry in the machine file.
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { return true; }
    }

    internal bool NeedsFolder(bool sources) => FolderId > 0 && (sources ? !string.IsNullOrEmpty(Prefix) :
        Catalog.FolderAssets.Count > 0 || RequiredQueues.Length > 0);

    internal async Task ReadResourcesAsync(OrchestratorClient? client, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var folder = client == null ? null : OrchestratorFolder.ById(FolderId);
        if (client != null)
        {
            if (Catalog.FolderAssets.Count > 256) Errors.Add("Require at most 256 Robot asset values.");
            else if (Catalog.FolderAssets.Count > 0 && RobotId == 0) Errors.Add("Supply the Robot ID for asset reads.");
            else foreach (string name in Catalog.FolderAssets)
            {
                try
                {
                    var value = await client.GetRobotAssetAsync(folder!, RobotId, name, token).ConfigureAwait(false);
                    Catalog.Assets.Add(name, value.Value);
                }
                catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
                {
                    token.ThrowIfCancellationRequested();
                    // The resolver reports unavailable bindings by logical key.
                }
            }
        }

        if (AvailableQueues != null) Catalog.VerifiedQueues.UnionWith(AvailableQueues);
        for (int i = 0; i < RequiredQueues.Length; i++)
        {
            string queue = RequiredQueues[i];
            try
            {
                if (Catalog.VerifiedQueues.Contains(queue)) continue;
                if (client != null && await client.QueueExistsAsync(folder!, queue, token).ConfigureAwait(false))
                {
                    Catalog.VerifiedQueues.Add(queue);
                    continue;
                }
            }
            catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { token.ThrowIfCancellationRequested(); }
            Errors.Add($"Required queue {i + 1} could not be verified.");
        }
    }

    private void ReadFile(string path, ConfigurationSource source)
    {
        try
        {
            using var stream = System.IO.File.OpenRead(Path.GetFullPath(path, ProjectDirectory));
            var settings = source == ConfigurationSource.Workbook ? WorkbookLayer.Read(stream) :
                Path.GetExtension(path).ToLowerInvariant() switch
                {
                    ".json" => StructuredLayer.Read(stream, false),
                    ".yml" or ".yaml" => StructuredLayer.Read(stream, true),
                    _ => throw new FormatException()
                };
            foreach (var (key, value) in settings)
                if (AddValue(key, value)) Catalog.Defaults[key] = new ConfigurationValue(value, source);
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex))
        {
            Errors.Add($"Cannot read {source}. Check its format and location.");
        }
    }

    private bool AddKey(string key)
    {
        if (!MachineConfiguration.ValidKey(key) || _keys.TryGetValue(key, out var prior) && prior != key)
        {
            Errors.Add("Invalid setting name or inconsistent capitalization across layers.");
            return false;
        }
        _keys[key] = key;
        return true;
    }

    private bool AddValue(string key, string value)
    {
        if (!AddKey(key)) return false;
        if (!RunConfiguration.IsReference(value)) _literals.Add(key);
        else if (Catalog.Credentials.ContainsKey(RunConfiguration.AssetName(value))) Catalog.SecretKeys.Add(key);
        return true;
    }
}
#pragma warning restore SUPEREXP001
