using System.Activities;
using System.Runtime.Serialization;
using Super.Extensions;
using Super.Json.Activities;

namespace Super.Config.Activities;

/// <summary>A handle to one live workflow's typed settings. It expires on unload.</summary>
[DataContract]
public sealed class LoadedConfiguration
{
    internal LoadedConfiguration(Guid id) => Id = id;

    [DataMember]
    internal Guid Id { get; private set; }
}

#pragma warning disable SUPEREXP001
// The run owns this catalog. Only a value-free identifier and a copy of the
// source names cross into WF variables and the workflow persistence store.
internal sealed class ConfigurationCatalog : ConfigurationLayers
{
    internal Dictionary<string, SettingRule> Rules { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, string> Provenance { get; } = new(StringComparer.Ordinal);
    /// <summary>The environment name of the loader. The rules of a feature flag can use it.</summary>
    internal string? EnvironmentName { get; init; }
    internal HashSet<string> VerifiedQueues { get; } = new(StringComparer.Ordinal);

    internal static (RunConfiguration Reader, ConfigurationCatalog Catalog) Current(
        ActivityContext context, LoadedConfiguration? handle)
    {
        if (SuperExtensions.SettingsForRun(context) is not RunConfiguration { Layers: ConfigurationCatalog catalog } reader ||
            handle != null && handle.Id != catalog.Id)
            throw new InvalidOperationException("Run Load Configuration in this workflow before reading its settings.");
        return (reader, catalog);
    }

    internal static void ThrowIfInvalid(List<string> errors)
    {
        if (errors.Count != 0)
            throw new InvalidOperationException("Configuration validation failed. " + string.Join(" ", errors));
    }

    // The initial pass resolves every requested key once and primes the same
    // policy-checked cache used by the extensions. Never expose provider errors.
    internal void Validate(RunConfiguration reader, List<string> errors, string? additional = null,
        string? schema = null, bool loading = false)
    {
        var checks = new Dictionary<string, SettingRule>(Rules, StringComparer.Ordinal);
        try
        {
            foreach (var (key, rule) in SettingRule.Parse(additional, Rules))
            {
                if (Rules.TryGetValue(key, out var original) && (original.Type == SettingType.Secret) != (rule.Type == SettingType.Secret))
                {
                    errors.Add($"{key} cannot change secret handling.");
                    continue;
                }
                checks[key] = rule;
            }
        }
        catch (FormatException) { errors.Add("Invalid setting declarations."); }

        var document = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (key, rule) in checks)
        {
            try
            {
                // Additional validation can require unloaded settings, but cannot
                // introduce a new provider read or change the workflow's snapshot.
                bool loaded = Rules.ContainsKey(key);
                bool level = loaded && key == SuperExtensionsSettingKeys.CaptureLevel;
                bool required = level && CaptureLevels.IsRequired(reader);
                var item = !loaded ? null : level && !required ? ReadLevel(reader) : reader.Resolve(key);
                if (required && !CaptureLevels.Accepts(item?.GetValue(), required))
                {
                    errors.Add($"{key} must name a capture level, because the machine configuration requires one.");
                    continue;
                }
                if (rule.Required && !rule.SatisfiesRequired(item?.GetValue())) errors.Add($"{key} is required.");
                if (item == null) continue;
                if (loading) Provenance[key] = item.Source.ToString();
                if (rule.Type == SettingType.Secret)
                {
                    if (item.GetValue().Length > 65536 || item.GetValue().Contains('\0')) throw new FormatException();
                }
                else document.Add(key, rule.ConvertValue(item.GetValue()));
            }
            catch (FormatException) { errors.Add($"{key} must be a valid {rule.Type} within its declared range."); }
            catch (ConfigurationFailure) { errors.Add($"{key} could not be resolved. Check the asset and policy."); }
        }
        if (string.IsNullOrWhiteSpace(schema)) return;
        try
        {
            int violations = JsonSchemaValidator.Validate(document, schema).Length;
            if (violations > 0) errors.Add($"JSON Schema validation found {violations} violation(s).");
        }
        catch (Exception ex) when (!ExceptionGuard.IsFatal(ex)) { errors.Add("Cannot apply the JSON Schema."); }
    }

    // Null if the run cannot use the override. It then logs a warning and uses the default.
    private static ConfigurationValue? ReadLevel(RunConfiguration reader)
    {
        try
        {
            return reader.Resolve(SuperExtensionsSettingKeys.CaptureLevel) is { } item &&
                CaptureLevels.Accepts(item.GetValue(), required: false) ? item : null;
        }
        catch (ConfigurationFailure ex) when (!ex.Vetoed) { return null; }
    }
}
#pragma warning restore SUPEREXP001
