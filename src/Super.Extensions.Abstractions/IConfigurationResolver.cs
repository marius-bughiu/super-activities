using System.Diagnostics.CodeAnalysis;

namespace Super.Extensions;

/// <summary>Origin of a resolved setting. Never includes the asset name, file path or setting value.</summary>
[Experimental("SUPEREXP001")]
public enum ConfigurationSource
{
    /// <summary>A variable in the job process.</summary>
    Environment,
    /// <summary>A value supplied to Super Initialize by the workflow.</summary>
    Workflow,
    /// <summary>A named asset supplied by the workflow or an asset provider.</summary>
    Asset,
    /// <summary>An administrator-controlled file on this machine.</summary>
    Machine,
    /// <summary>A non-secret project default.</summary>
    Project,
    /// <summary>A default imported from the REFramework workbook.</summary>
    Workbook,
    /// <summary>A default in the selected JSON or YAML file.</summary>
    BaseFile,
    /// <summary>A value in the selected environment's overlay file.</summary>
    Overlay,
    /// <summary>An explicit Load Configuration input.</summary>
    Override,
    /// <summary>The operator's signed policy, which tightened the value of another source.</summary>
    Policy,
}

/// <summary>A resolved value with a printable origin. Treat its contents as sensitive.</summary>
[Experimental("SUPEREXP001")]
public sealed class ConfigurationValue(string value, ConfigurationSource source)
{
    /// <summary>Where the value came from.</summary>
    public ConfigurationSource Source { get; } = source;
    /// <summary>Read the value for immediate use. Never put it in a diagnostic.</summary>
    public string GetValue() => value;
    /// <summary>Print only the source.</summary>
    public override string ToString() => Source.ToString();
}

/// <summary>Resolves settings in a single workflow instance, including explicit asset references.</summary>
[Experimental("SUPEREXP001")]
public interface IConfigurationResolver
{
    /// <summary>
    /// Resolve a logical key such as Super.AppInsights.Enabled, returning null when absent.
    /// For credentials set secret to true. This forbids literal file and project defaults.
    /// A sink can specify its standard environment variable as a fallback to its SUPER_ name.
    /// </summary>
    ConfigurationValue? Resolve(string key, bool secret = false, string? environmentVariable = null);
}

/// <summary>A trusted host service for reading an asset in the current job's folder.</summary>
[Experimental("SUPEREXP001")]
public interface IConfigurationAssetProvider
{
    /// <summary>Read a named asset or credential. Return null if it is unavailable.</summary>
    string? GetValue(string name);
}

/// <summary>A host policy may reject the selected setting. It cannot replace it or enable a disabled extension.</summary>
[Experimental("SUPEREXP001")]
public interface IConfigurationPolicy
{
    /// <summary>Return false to reject a value and stop initialization without trying a lower priority source.</summary>
    bool Allows(string key, ConfigurationValue value);
}
